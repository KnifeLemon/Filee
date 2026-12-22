// Pictures of an OFD: PNG, JPEG, GIF, BMP, TIFF and JPEG XR as the XPS reader decodes them, JBIG2 (scanned pages) and
// JPEG 2000 through Filee's own decoders.

using Filee.Core.Conversion;
using Filee.Engines.Djvu;
using Filee.Engines.Jpeg2000;
using Filee.Engines.Pdf;
using Filee.Engines.Xps;
using SkiaSharp;

namespace Filee.Engines.Ofd;

internal static class OfdPictures
{
    /// <summary>The first bytes of a JBIG2 file (T.88, Annex D.4.1).</summary>
    private static ReadOnlySpan<byte> Jbig2File => [0x97, 0x4A, 0x42, 0x32, 0x0D, 0x0A, 0x1A, 0x0A];

    /// <summary>
    /// A picture part; null when it is damaged, larger than <paramref name="maxPixels"/> or of a kind Filee doesn't read.
    /// <paramref name="format"/> is what the resource calls it (or its extension): a bare JBIG2 stream has no mark of its own.
    /// </summary>
    public static SKImage? Decode(byte[]? bytes, string? format, long maxPixels)
    {
        if (bytes is null or { Length: < 8 })
            return null;
        try
        {
            if (bytes.AsSpan().StartsWith(Jbig2File))
                return Jbig2(Segments(bytes), maxPixels);
            if (Jpeg2000Decoder.IsJpeg2000(bytes))
            {
                var picture = Jpeg2000Decoder.Decode(bytes, PdfJpxPictures.Limits);
                using var pixels = PdfJpxPictures.Bitmap(picture.Rgba(), picture.Width, picture.Height);
                return SKImage.FromBitmap(pixels);
            }
            if (XpsDocument.Decode(bytes, null, maxPixels) is { } image)
                return image.Image;
            return format?.Trim('.', ' ').ToUpperInvariant() is "JB2" or "JBIG2" or "GBIG2" or "JBG2" ? Jbig2(bytes, maxPixels) : null;
        }
        catch (Exception ex) when (ex is InvalidDataException or NotSupportedException or ConversionRefusedException or ArgumentException
                                       or IndexOutOfRangeException or OverflowException)
        {
            return null; // left out and counted; the page is still drawn
        }
    }

    /// <summary>The segments of a JBIG2 file without its header, as other files embed them.</summary>
    private static byte[] Segments(byte[] file)
    {
        if (file.Length < 13)
            throw new InvalidDataException("The JBIG2 file is cut short.");
        if ((file[8] & 1) == 0)
            throw new NotSupportedException("JBIG2 files in the random-access organisation aren't read.");
        // The page count follows the flags unless they say it is unknown.
        return file[((file[8] & 2) != 0 ? 9 : 13)..];
    }

    private static SKImage? Jbig2(byte[] data, long maxPixels)
    {
        var page = Jbig2Decoder.Decode(data, limits: Jbig2Limits.Default with { MaxBitmapPixels = Math.Min(maxPixels, Jbig2Limits.Default.MaxBitmapPixels) });
        if (page.Width <= 0 || page.Height <= 0)
            return null;
        var gray = new byte[page.Pixels.Length];
        for (var i = 0; i < gray.Length; i++)
            gray[i] = page.Pixels[i] == 0 ? (byte)255 : (byte)0;
        return SKImage.FromPixelCopy(new SKImageInfo(page.Width, page.Height, SKColorType.Gray8, SKAlphaType.Opaque), gray, page.Width);
    }

    /// <summary><paramref name="image"/> with the brightness of <paramref name="mask"/>, scaled to its size, as its alpha.</summary>
    public static SKImage? Masked(SKImage image, SKImage mask)
    {
        using var pixels = Pixels(image);
        using var surface = SKSurface.Create(new SKImageInfo(image.Width, image.Height, SKColorType.Rgba8888, SKAlphaType.Premul));
        if (pixels is null || surface is null)
            return null;
        surface.Canvas.Clear(SKColors.Black);
        surface.Canvas.DrawImage(mask, SKRect.Create(mask.Width, mask.Height), SKRect.Create(image.Width, image.Height),
            new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
        using var drawn = surface.Snapshot();
        using var alpha = Pixels(drawn);
        if (alpha is null)
            return null;
        var target = pixels.GetPixelSpan();
        var source = alpha.GetPixelSpan();
        for (var i = 0; i + 3 < target.Length; i += 4)
        {
            var light = (source[i] * 77 + source[i + 1] * 151 + source[i + 2] * 28) >> 8;
            target[i + 3] = (byte)(target[i + 3] * light / 255);
        }
        pixels.SetImmutable();
        return SKImage.FromBitmap(pixels);
    }

    /// <summary>
    /// An opaque seal picture as ink on paper: white becomes clear and other colours as translucent as they are light, so
    /// the text under the stamp stays readable. A picture with transparent pixels is returned as it is.
    /// </summary>
    public static SKImage Ink(SKImage image)
    {
        using var pixels = Pixels(image);
        if (pixels is null)
            return image;
        var data = pixels.GetPixelSpan();
        for (var i = 3; i < data.Length; i += 4)
        {
            if (data[i] != 255)
                return image;
        }
        for (var i = 0; i + 3 < data.Length; i += 4)
        {
            var white = Math.Min(data[i], Math.Min(data[i + 1], data[i + 2]));
            var alpha = 255 - white;
            for (var c = 0; c < 3 && alpha > 0; c++)
                data[i + c] = (byte)((data[i + c] - white) * 255 / alpha);
            data[i + 3] = (byte)alpha;
        }
        pixels.SetImmutable();
        return SKImage.FromBitmap(pixels) ?? image;
    }

    /// <summary>The picture's pixels as R, G, B, A (alpha not premultiplied); null when it can't be decoded.</summary>
    private static SKBitmap? Pixels(SKImage image)
    {
        var bitmap = new SKBitmap(new SKImageInfo(image.Width, image.Height, SKColorType.Rgba8888, SKAlphaType.Unpremul));
        if (image.ReadPixels(bitmap.Info, bitmap.GetPixels(), bitmap.RowBytes, 0, 0))
            return bitmap;
        bitmap.Dispose();
        return null;
    }
}
