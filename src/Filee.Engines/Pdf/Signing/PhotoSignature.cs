// Takes the ink of a signature out of a photo or scan and leaves the paper transparent.

using SkiaSharp;

namespace Filee.Engines.Pdf.Signing;

/// <summary>
/// Takes the ink of a signature out of a photo or scan and leaves the paper transparent. The photo
/// is read once, so trying other settings is quick.
/// </summary>
public sealed class PhotoSignature : IDisposable
{
    private const int MaxSide = 1400;
    private const int PreviewSide = 1000;
    // Enough for a signature far from the camera, without keeping the largest photos in memory.
    private const int StoredSide = 4000;

    private readonly Lock _lock = new();
    private readonly SKBitmap _photo;
    private bool _disposed;

    private PhotoSignature(SKBitmap photo) => _photo = photo;

    /// <summary>Reads a picture file (PNG, JPG, WEBP, BMP…). Returns null if it isn't one.</summary>
    public static PhotoSignature? Open(byte[] image) => Load(image) is { } photo ? new(photo) : null;

    /// <summary>
    /// Extracts the signature and crops it. Each pixel is compared with the paper around it, so
    /// shadows and uneven light don't end up as ink.
    /// </summary>
    /// <param name="ink">Colour given to the signature, unless it keeps the colours of the photo.</param>
    /// <param name="sensitivity">From 0 (only dark ink) to 1 (faint ink too).</param>
    /// <param name="crop">The part of the upright photo to use, in fractions from 0 to 1, or null for all of it.</param>
    /// <param name="keepColors">Whether the ink keeps the colours it was photographed in, instead of getting one colour.</param>
    /// <returns>The signature, or null if no ink was found.</returns>
    public RasterSignature? Extract(InkColor ink, double sensitivity = 0.5, RectD? crop = null, bool keepColors = false)
    {
        using var bitmap = Part(crop ?? new(0, 0, 1, 1), MaxSide);
        if (bitmap is null) return null;
        int w = bitmap.Width, h = bitmap.Height;
        var pixels = bitmap.Pixels;

        // A picture that already has a transparent background needs no separation.
        var alpha = pixels.Count(p => p.Alpha < 128) > pixels.Length / 20
            ? Array.ConvertAll(pixels, p => p.Alpha)
            : SeparateInk(pixels, w, h, sensitivity);

        if (FindInk(alpha, w, h) is not { } found) return null;

        using var result = new SKBitmap(new SKImageInfo(found.Width, found.Height, SKColorType.Rgba8888, SKAlphaType.Unpremul));
        var output = new SKColor[found.Width * found.Height];
        for (var y = 0; y < found.Height; y++)
            for (var x = 0; x < found.Width; x++)
            {
                var at = (y + found.Top) * w + x + found.Left;
                output[y * found.Width + x] = keepColors
                    ? new SKColor(pixels[at].Red, pixels[at].Green, pixels[at].Blue, alpha[at])
                    : new SKColor(ink.R, ink.G, ink.B, alpha[at]);
            }
        result.Pixels = output;

        using var png = result.Encode(SKEncodedImageFormat.Png, 100);
        return new(png.ToArray(), found.Width, found.Height, keepColors ? null : ink.ToHex(), keepColors);
    }

    /// <summary>The photo upright and small enough for the screen, as a PNG.</summary>
    public byte[]? Preview()
    {
        using var bitmap = Part(new(0, 0, 1, 1), PreviewSide);
        using var png = bitmap?.Encode(SKEncodedImageFormat.Png, 100);
        return png?.ToArray();
    }

    public void Dispose()
    {
        // It may still be in use by a calculation in the background.
        lock (_lock)
        {
            _disposed = true;
            _photo.Dispose();
        }
    }

    // Crops before making it smaller, so a signature far from the camera keeps its detail.
    private SKBitmap? Part(RectD crop, int maxSide)
    {
        lock (_lock)
        {
            if (_disposed) return null;
            int left = Pixel(crop.X, _photo.Width - 1), right = Pixel(crop.Right, _photo.Width);
            int top = Pixel(crop.Y, _photo.Height - 1), bottom = Pixel(crop.Bottom, _photo.Height);
            using var part = new SKBitmap();
            return _photo.ExtractSubset(part, new SKRectI(left, top, Math.Max(left + 1, right), Math.Max(top + 1, bottom)))
                ? Shrink(part, maxSide)
                : null;
        }

        static int Pixel(double fraction, int size) => Math.Clamp((int)Math.Round(fraction * size), 0, size);
    }

    /// <summary>Paints every pixel of a PNG with one colour and keeps its transparency.</summary>
    public static byte[] Recolor(byte[] png, InkColor ink)
    {
        using var source = SKBitmap.Decode(png, new SKImageInfo(0, 0, SKColorType.Rgba8888, SKAlphaType.Unpremul) with
        {
            Width = SKBitmap.DecodeBounds(png).Width,
            Height = SKBitmap.DecodeBounds(png).Height,
        });
        source.Pixels = Array.ConvertAll(source.Pixels, p => new SKColor(ink.R, ink.G, ink.B, p.Alpha));
        using var result = source.Encode(SKEncodedImageFormat.Png, 100);
        return result.ToArray();
    }

    private static byte[] SeparateInk(SKColor[] pixels, int w, int h, double sensitivity)
    {
        var gray = Array.ConvertAll(pixels, p => 0.299 * p.Red + 0.587 * p.Green + 0.114 * p.Blue);

        // Summed-area table: gives the average of any rectangle in constant time.
        var integral = new double[(w + 1) * (h + 1)];
        for (var y = 0; y < h; y++)
        {
            double row = 0;
            for (var x = 0; x < w; x++)
            {
                row += gray[y * w + x];
                integral[(y + 1) * (w + 1) + x + 1] = integral[y * (w + 1) + x + 1] + row;
            }
        }

        const double softness = 0.14;
        var radius = Math.Max(8, Math.Max(w, h) / 12);
        var low = 0.34 - 0.28 * Math.Clamp(sensitivity, 0, 1);
        var alpha = new byte[w * h];
        for (var y = 0; y < h; y++)
            for (var x = 0; x < w; x++)
            {
                int x0 = Math.Max(0, x - radius), x1 = Math.Min(w, x + radius + 1);
                int y0 = Math.Max(0, y - radius), y1 = Math.Min(h, y + radius + 1);
                var sum = integral[y1 * (w + 1) + x1] - integral[y0 * (w + 1) + x1]
                    - integral[y1 * (w + 1) + x0] + integral[y0 * (w + 1) + x0];
                var paper = sum / ((x1 - x0) * (y1 - y0));
                var t = Math.Clamp(((paper - gray[y * w + x]) / Math.Max(1, paper) - low) / softness, 0, 1);
                alpha[y * w + x] = (byte)Math.Round(255 * t * t * (3 - 2 * t));
            }
        return alpha;
    }

    // Rows and columns with a single dark pixel are dust, not ink.
    private static SKRectI? FindInk(byte[] alpha, int w, int h)
    {
        var rows = new int[h];
        var columns = new int[w];
        for (var y = 0; y < h; y++)
            for (var x = 0; x < w; x++)
            {
                if (alpha[y * w + x] < 64) continue;
                rows[y]++;
                columns[x]++;
            }
        int left = Array.FindIndex(columns, n => n > 1), right = Array.FindLastIndex(columns, n => n > 1);
        int top = Array.FindIndex(rows, n => n > 1), bottom = Array.FindLastIndex(rows, n => n > 1);
        if (left < 0 || top < 0) return null;
        return new SKRectI(Math.Max(0, left - 2), Math.Max(0, top - 2), Math.Min(w, right + 3), Math.Min(h, bottom + 3));
    }

    private static SKBitmap? Load(byte[] image)
    {
        using var data = SKData.CreateCopy(image);
        using var codec = SKCodec.Create(data);
        if (codec is null) return null;
        using var decoded = SKBitmap.Decode(
            codec, new SKImageInfo(codec.Info.Width, codec.Info.Height, SKColorType.Rgba8888, SKAlphaType.Unpremul));
        if (decoded is null) return null;

        using var stored = Shrink(decoded, StoredSide);
        return stored is null ? null : Upright(stored, codec.EncodedOrigin);
    }

    private static SKBitmap? Shrink(SKBitmap source, int maxSide)
    {
        var scale = Math.Min(1, (double)maxSide / Math.Max(source.Width, source.Height));
        int w = Math.Max(1, (int)(source.Width * scale)), h = Math.Max(1, (int)(source.Height * scale));
        return source.Resize(
            new SKImageInfo(w, h, SKColorType.Rgba8888, SKAlphaType.Unpremul),
            new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
    }

    // Phones save the sensor picture and a tag that says how to turn it.
    private static SKBitmap Upright(SKBitmap source, SKEncodedOrigin origin)
    {
        int w = source.Width, h = source.Height;
        var swap = origin is SKEncodedOrigin.LeftTop or SKEncodedOrigin.RightTop
            or SKEncodedOrigin.RightBottom or SKEncodedOrigin.LeftBottom;
        int outW = swap ? h : w, outH = swap ? w : h;
        var from = source.Pixels;
        var to = new SKColor[from.Length];
        for (var y = 0; y < outH; y++)
            for (var x = 0; x < outW; x++)
            {
                var (sx, sy) = origin switch
                {
                    SKEncodedOrigin.TopRight => (w - 1 - x, y),
                    SKEncodedOrigin.BottomRight => (w - 1 - x, h - 1 - y),
                    SKEncodedOrigin.BottomLeft => (x, h - 1 - y),
                    SKEncodedOrigin.LeftTop => (y, x),
                    SKEncodedOrigin.RightTop => (y, h - 1 - x),
                    SKEncodedOrigin.RightBottom => (w - 1 - y, h - 1 - x),
                    SKEncodedOrigin.LeftBottom => (w - 1 - y, x),
                    _ => (x, y),
                };
                to[y * outW + x] = from[sy * w + sx];
            }
        return new SKBitmap(new SKImageInfo(outW, outH, SKColorType.Rgba8888, SKAlphaType.Unpremul)) { Pixels = to };
    }
}
