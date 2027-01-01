// Nearly black camera RAWs (#1890): LibRaw's automatic brightness scales a picture until its brightest hundredth
// reaches white. On a photo that comes close to the camera's exposure; on a dark frame (the lens cap on, as
// astrophotographers take them) the brightest pixels are noise, which then fills the whole range. ImageMagick's DNG
// reader can only turn the automatic brightness on or off, so a picture that may be a dark frame is read a second time
// without it, and that reading is kept when it is nearly black.

using ImageMagick;

namespace Filee.Engines.Magick;

/// <summary>Keeps a nearly black camera RAW nearly black.</summary>
internal static class RawDarkFrame
{
    /// <summary>
    /// The brightest a dark frame's pixels are, in LibRaw's 8-bit values without the automatic brightness: 0.7 % of the
    /// sensor's range, seven stops below white. The dark frame of #1890 (1 s, ISO 800) stays at 5 or below; a picture
    /// whose brightest part is five stops below white has 33 there.
    /// </summary>
    private const int Darkest = 8;

    /// <summary>The part of the pixels that may be brighter: hot pixels, which every sensor has.</summary>
    private const double HotPixels = 0.001;

    /// <summary>
    /// Whether the brightened picture looks the same all over, as noise does. Nearly every photo has light and dark
    /// parts, so it is spared the second reading.
    /// </summary>
    public static bool MayBe(IMagickImage<byte> brightened)
    {
        using var small = brightened.Clone();
        // Some of the pixels are enough for the averages, and take a tenth of the time of all of them.
        small.Sample(new MagickGeometry(256, 256) { IgnoreAspectRatio = true });
        small.Scale(new MagickGeometry(16, 16) { IgnoreAspectRatio = true });
        small.Grayscale();
        return PixelBytes.Read(small, "R") is { Length: > 0 } pixels && pixels.Max() - pixels.Min() < 96;
    }

    /// <summary>The picture read without the automatic brightness when that leaves it nearly black, else null.</summary>
    /// <param name="settings">What the picture was read with; the automatic brightness is turned off in it.</param>
    public static MagickImageCollection? TryRead(string path, MagickReadSettings settings)
    {
        settings.SetDefine(MagickFormat.Dng, "no-auto-bright", true);
        var images = new MagickImageCollection();
        var dark = false;
        try
        {
            images.Read(path, settings);
            dark = IsNearlyBlack(images[0]);
            return dark ? images : null;
        }
        finally
        {
            if (!dark)
                images.Dispose();
        }
    }

    private static bool IsNearlyBlack(IMagickImage<byte> image)
    {
        if (PixelBytes.Read(image, PixelMapping.RGB) is not { } pixels)
            return false;
        var brighter = 0;
        for (var i = 0; i + 2 < pixels.Length; i += 3)
        {
            if (Math.Max(pixels[i], Math.Max(pixels[i + 1], pixels[i + 2])) > Darkest)
                brighter++;
        }
        return brighter <= pixels.Length / 3 * HotPixels;
    }
}
