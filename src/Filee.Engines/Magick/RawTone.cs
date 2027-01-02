// Camera RAW tones (#1545, #1890): LibRaw writes its 8-bit pixels with its default BT.709 curve (gamm = 0.45, 4.5),
// but ImageMagick's DNG reader has no setting to change it and Filee treats the pixels as sRGB, so mid and dark tones
// came out too dark (18 % grey: 104 instead of 118). LibRaw's automatic brightness is off in ImageReader and Filee's
// own safe gain (RawAutoBrightness) is applied here with the curve, once, when the file is read.

using ImageMagick;

namespace Filee.Engines.Magick;

/// <summary>Turns the BT.709 tone curve LibRaw writes into the sRGB curve, with Filee's automatic brightness.</summary>
internal static class RawTone
{
    private static readonly Lazy<byte[]> Neutral = new(() => BuildTable(1));

    /// <summary>For each 8-bit value written with LibRaw's BT.709 curve, the 8-bit sRGB value of the same light.</summary>
    internal static byte[] Bt709ToSrgbTable() => (byte[])Neutral.Value.Clone();

    /// <summary>
    /// Applies Filee's automatic brightness (<see cref="RawAutoBrightness"/>) and then the sRGB curve to the colour
    /// channels of every frame decoded with LibRaw's automatic brightness off (#1890); alpha, if any, is left as it is.
    /// </summary>
    public static void Develop(MagickImageCollection images) => Transform(images, autoBrightness: true);

    /// <summary>Applies the curve to the colour channels of every frame (alpha, if any, is left as it is).</summary>
    public static void ToSrgb(MagickImageCollection images) => Transform(images, autoBrightness: false);

    private static void Transform(MagickImageCollection images, bool autoBrightness)
    {
        foreach (var image in images)
        {
            var pixels = PixelBytes.Read(image, PixelMapping.RGB);
            if (pixels is null)
                continue;
            var table = autoBrightness ? Table(RawAutoBrightness.Gain(pixels)) : Neutral.Value;
            for (var i = 0; i < pixels.Length; i++)
                pixels[i] = table[pixels[i]];
            image.ImportPixels(pixels, new PixelImportSettings(image.Width, image.Height, StorageType.Char, PixelMapping.RGB));
        }
    }

    private static byte[] Table(double gain) => gain == 1 ? Neutral.Value : BuildTable(gain);

    private static byte[] BuildTable(double gain)
    {
        var table = new byte[256];
        for (var i = 0; i < table.Length; i++)
        {
            var v = i / 255.0;
            // BT.709 back to linear light (LibRaw: gamm[0] = 0.45, gamm[1] = 4.5).
            var linear = v < 0.081 ? v / 4.5 : Math.Pow((v + 0.099) / 1.099, 1 / 0.45);
            linear = Math.Min(1, linear * gain);
            // Linear light to sRGB.
            var srgb = linear <= 0.0031308 ? 12.92 * linear : 1.055 * Math.Pow(linear, 1 / 2.4) - 0.055;
            table[i] = (byte)Math.Clamp((int)Math.Round(srgb * 255.0), 0, 255);
        }
        return table;
    }
}
