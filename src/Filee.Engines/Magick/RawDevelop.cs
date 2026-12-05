// Camera RAW settings (#1551) applied to the decoded picture. LibRaw, through ImageMagick, takes only the white balance
// and the demosaicing (ImageReader.Settings); every other setting is applied here, after RawTone's sRGB curve: exposure
// and the temperature and tint fine-tuning in linear light, then the tone sliders and contrast as curves, all in one
// lookup table per channel; then saturation, noise reduction and sharpening. The same steps run on the "Develop RAW"
// preview, which is the picture scaled down: sharpening reaches proportionally less far there, and noise reduction is
// lighter, as the scaled-down picture has less noise. The curves' shapes and strengths are judgement (#1551's probes),
// not a match for any other program.

using Filee.Core.Presets;
using ImageMagick;

namespace Filee.Engines.Magick;

/// <summary>Develops a decoded camera RAW picture with a preset's Camera RAW settings.</summary>
internal static class RawDevelop
{
    /// <summary>How far the full temperature or tint slider moves a channel's light (a gain of 1 ± this).</summary>
    private const double ColourShift = 0.3;

    /// <summary>
    /// How far the full highlights or shadows slider moves the tone it acts on most, as a part of the whole range. A
    /// larger value would turn the curve back on itself (darker input coming out lighter) near black or white.
    /// </summary>
    private const double ToneShift = 0.1;

    /// <summary>How far the full whites or blacks slider moves white or black, as a part of the whole range.</summary>
    private const double EndShift = 0.15;

    /// <summary>
    /// The unsharp mask's radius (sigma) on the full picture, in pixels, at every strength (the slider sets the
    /// amount). A smaller preview scales it down, to no less than 0.3 (judgement: a smaller sigma barely sharpens), so
    /// on a picture over 8,000 px the preview's sharpening reaches a little further than the file's.
    /// </summary>
    private const double SharpenSigma = 1.5;

    /// <summary>The unsharp mask's strength at full sharpening.</summary>
    private const double SharpenAmount = 1.5;

    /// <summary>The wavelet threshold at full noise reduction, in percent of the full range.</summary>
    private const double DenoisePercent = 12;

    /// <summary>
    /// On a scaled-down preview the threshold is this power of the scale: scaling averages the noise away, so the full
    /// threshold would smooth it about twice as much as the converted picture looks once scaled down. Measured on real
    /// NEF, ARW, CR3 and PEF files at 50 and 100: the preview keeps 88–100% of the conversion's fine detail, against
    /// 45–62% with the full threshold (listed in #1551's PR).
    /// </summary>
    private const double DenoiseScalePower = 0.8;

    /// <summary>
    /// Develops <paramref name="image"/> (8 bits a channel, sRGB) with <paramref name="options"/>. Neutral settings
    /// change no pixel. <paramref name="detailScale"/> is the picture's size against the full picture (below 1 on a
    /// preview), so sharpening reaches as far in proportion and noise reduction looks as it will. Alpha, if any, is
    /// kept. <paramref name="cancellationToken"/> is asked before noise reduction and before sharpening, the longest
    /// steps on a large picture.
    /// </summary>
    public static void Apply(IMagickImage<byte> image, RawDevelopOptions options, double detailScale = 1,
        CancellationToken cancellationToken = default)
    {
        var o = options.Clamped();
        if (image.ChannelCount - (image.HasAlpha ? 1 : 0) == 1)
        {
            // A grey picture with one channel (as a monochrome sensor's may read; shown on a synthetic one only): no
            // colour to move. One channel takes the last of R, G, B imported, so the three must stay equal.
            o.Temperature = 0;
            o.Tint = 0;
            o.Saturation = 0;
        }
        if (o.IsNeutral)
            return;

        if (HasToneOrColour(o))
        {
            var tables = Tables(o);
            using var all = image.GetPixels();
            var pixels = all.ToByteArray(PixelMapping.RGB);
            if (pixels is not null)
            {
                var saturation = 1 + o.Saturation / 100.0;
                for (var i = 0; i + 2 < pixels.Length; i += 3)
                {
                    double r = tables[0][pixels[i]], g = tables[1][pixels[i + 1]], b = tables[2][pixels[i + 2]];
                    if (o.Saturation != 0)
                    {
                        var luma = 0.2126 * r + 0.7152 * g + 0.0722 * b;
                        r = luma + (r - luma) * saturation;
                        g = luma + (g - luma) * saturation;
                        b = luma + (b - luma) * saturation;
                    }
                    pixels[i] = ToByte(r);
                    pixels[i + 1] = ToByte(g);
                    pixels[i + 2] = ToByte(b);
                }
                image.ImportPixels(pixels, new PixelImportSettings(image.Width, image.Height, StorageType.Char, PixelMapping.RGB));
            }
        }

        if (o.NoiseReduction > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var threshold = DenoisePercent * o.NoiseReduction / 100.0 * Math.Pow(Math.Clamp(detailScale, 0.01, 1), DenoiseScalePower);
            image.WaveletDenoise(new Percentage(threshold));
        }

        if (o.Sharpening > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var sigma = Math.Max(0.3, SharpenSigma * Math.Clamp(detailScale, 0, 1));
            image.UnsharpMask(0, sigma, SharpenAmount * o.Sharpening / 100.0, 0, Channels.RGB);
        }
    }

    private static bool HasToneOrColour(RawDevelopOptions o) =>
        o.Exposure != 0 || o.Temperature != 0 || o.Tint != 0 || o.Contrast != 0 || o.Highlights != 0 || o.Shadows != 0
        || o.Whites != 0 || o.Blacks != 0 || o.Saturation != 0;

    private static byte ToByte(double v) => (byte)Math.Clamp((int)Math.Round(v), 0, 255);

    /// <summary>
    /// For each channel (R, G, B) and each 8-bit value, the value after exposure, temperature and tint (in linear
    /// light) and the tone curves (on sRGB values), from 0 to 255 but not rounded.
    /// </summary>
    internal static double[][] Tables(RawDevelopOptions o)
    {
        var exposure = Math.Pow(2, o.Exposure);
        var warm = o.Temperature / 100.0 * ColourShift;
        var magenta = o.Tint / 100.0 * ColourShift;
        double[] gains = [exposure * (1 + warm), exposure * (1 - magenta), exposure * (1 - warm)];
        var tables = new double[3][];
        for (var c = 0; c < 3; c++)
        {
            tables[c] = new double[256];
            for (var v = 0; v < 256; v++)
            {
                var x = Encode(Math.Min(1, Decode(v / 255.0) * gains[c]));
                x = Tone(x, o);
                tables[c][v] = Math.Clamp(x, 0, 1) * 255;
            }
        }
        return tables;
    }

    /// <summary>
    /// The tone sliders and contrast on one sRGB value from 0 to 1, each a curve that never turns back.
    /// </summary>
    internal static double Tone(double x, RawDevelopOptions o)
    {
        // Blacks and whites move black and white themselves, fading toward the other end.
        x += o.Blacks / 100.0 * EndShift * Math.Pow(1 - x, 3);
        x += o.Whites / 100.0 * EndShift * Math.Pow(x, 3);
        x = Math.Clamp(x, 0, 1);
        // Shadows act most at a quarter, highlights at three quarters; black and white stay where they are.
        x += o.Shadows / 100.0 * ToneShift * ShadowWeight(x);
        x += o.Highlights / 100.0 * ToneShift * ShadowWeight(1 - x);
        // Contrast: an S curve through the middle, with black and white in place.
        var u = 2 * x - 1;
        x += 0.5 * (o.Contrast / 100.0) * (x - 0.5) * (1 - u * u);
        return x;
    }

    /// <summary>x(1 − x)³, scaled to 1 at its peak (x = ¼).</summary>
    private static double ShadowWeight(double x) => x * Math.Pow(1 - x, 3) / (0.25 * Math.Pow(0.75, 3));

    private static double Decode(double v) => v <= 0.04045 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4);

    private static double Encode(double l) => l <= 0.0031308 ? 12.92 * l : 1.055 * Math.Pow(l, 1 / 2.4) - 0.055;
}
