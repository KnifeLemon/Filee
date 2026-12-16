// The "Develop RAW" window's preview (#1551). Decoding a RAW takes 0.3 to 1.2 s (measured on real NEF, ARW and CR3
// files, listed in #1551's PR), so it is read once (with what LibRaw is told: the picture, white balance and
// demosaicing), turned upright and scaled down; each slider then develops a copy of that with the same steps a
// conversion takes (RawDevelop). Only a change to what LibRaw is told reads the RAW again.

using Filee.Core.Presets;
using ImageMagick;

namespace Filee.Engines.Magick;

/// <summary>A camera RAW read for the preview: upright, scaled down, before the sliders.</summary>
internal sealed class RawPreviewPicture(MagickImage picture, int width, int height, bool isCameraJpeg) : IDisposable
{
    /// <summary>The picture, at most the size asked for along its longer side.</summary>
    public MagickImage Picture { get; } = picture;

    /// <summary>The full picture's size, upright.</summary>
    public int Width { get; } = width;

    public int Height { get; } = height;

    /// <summary>The camera's JPEG is shown, which the sliders don't change.</summary>
    public bool IsCameraJpeg { get; } = isCameraJpeg;

    /// <summary>The preview's size against the full picture's (1 when it wasn't scaled down).</summary>
    public double DetailScale => (double)Math.Max(Picture.Width, Picture.Height) / Math.Max(1, Math.Max(Width, Height));

    public void Dispose() => Picture.Dispose();
}

/// <summary>Reads and develops the "Develop RAW" preview.</summary>
internal static class RawPreview
{
    /// <summary>
    /// Reads <paramref name="path"/> as a conversion with <paramref name="options"/> does before the sliders (the
    /// picture, white balance and demosaicing only), upright, at most <paramref name="maxSide"/> pixels along its
    /// longer side.
    /// </summary>
    public static RawPreviewPicture Decode(string path, RawDevelopOptions options, uint maxSide)
    {
        var decode = new RawDevelopOptions { Picture = options.Picture, WhiteBalance = options.WhiteBalance, Demosaic = options.Demosaic };
        using var images = ImageReader.ReadRaw(path, decode);
        var isCamera = options.Picture == RawPicture.CameraJpeg && images[0].Format is MagickFormat.Jpeg or MagickFormat.Jpg;
        // Taken out of the collection rather than copied, so a full-size picture is held once.
        var picture = (MagickImage)images[0];
        images.RemoveAt(0);
        try
        {
            picture.AutoOrient();
            picture.ResetPage();
            var (width, height) = ((int)picture.Width, (int)picture.Height);
            if (Math.Max(picture.Width, picture.Height) > maxSide)
                picture.Resize(new MagickGeometry(maxSide, maxSide) { Greater = true });
            return new RawPreviewPicture(picture, width, height, isCamera);
        }
        catch
        {
            picture.Dispose();
            throw;
        }
    }

    /// <summary>A copy of <paramref name="decoded"/> developed with <paramref name="options"/>' sliders.</summary>
    public static MagickImage Develop(RawPreviewPicture decoded, RawDevelopOptions options)
    {
        var copy = (MagickImage)decoded.Picture.Clone();
        if (!decoded.IsCameraJpeg)
            RawDevelop.Apply(copy, options, decoded.DetailScale);
        return copy;
    }

    /// <summary>What <see cref="Decode"/> reads with: settings with the same key read the same picture.</summary>
    public static (RawPicture Picture, RawWhiteBalance WhiteBalance, RawDemosaic Demosaic) DecodeKey(RawDevelopOptions options) =>
        (options.Picture, options.WhiteBalance, options.Demosaic);
}
