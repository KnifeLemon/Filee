// Camera RAW auto-brightness (#1890): LibRaw's automatic brightness maps the 99th percentile of the decoded picture
// to white, which comes close to the camera's exposure on a normal photo. On a dark frame that percentile is only
// sensor noise, so the noise is stretched over the whole range (the DJI Mini 5 Pro dark frame came out purple, average
// 76 of 255 against the camera preview's 0.7). Filee decodes with LibRaw's automatic brightness off and applies this
// gain instead: the same 99th percentile, but a frame whose brightest percentile lies below the noise floor keeps the
// light the sensor recorded, and above it the gain ramps in so noise is never pushed straight to white.

namespace Filee.Engines.Magick;

/// <summary>Filee's automatic brightness for a decoded camera RAW, without stretching near-black noise.</summary>
internal static class RawAutoBrightness
{
    /// <summary>
    /// The linear light below which a RAW holds only the black noise of the sensor: 2% of the full range (judgement:
    /// the dark frame of #1890 has its 99th percentile at 0.35%, while the darkest real photo tested is at 18%).
    /// </summary>
    internal const double NoiseFloor = 0.02;

    /// <summary>LibRaw's largest gain: its histogram stops at bin 33 of 8,192 (0.4% of white), 65535 / 264.</summary>
    internal const double MaxGain = 65535.0 / (33 * 8);

    /// <summary>
    /// LibRaw's default <c>auto_bright_thr</c>: the fraction of the picture whose light is allowed to reach white.
    /// </summary>
    private const double WhiteFraction = 0.01;

    /// <summary>
    /// The gain for the 8-bit BT.709 pixels LibRaw wrote with automatic brightness off, where the picture's per-channel
    /// 99th percentile is what LibRaw's own automatic brightness would map to white. A percentile at or below
    /// <see cref="NoiseFloor"/> changes nothing; above it the gain is at most <c>percentile / NoiseFloor</c>, reaching
    /// the full gain once the percentile is at least the square root of the floor.
    /// </summary>
    public static double Gain(ReadOnlySpan<byte> rgb)
    {
        var pixels = rgb.Length / 3;
        if (pixels == 0)
            return 1;

        var histogram = new int[3 * 256];
        for (var i = 0; i < pixels; i++)
        {
            histogram[rgb[i * 3]]++;
            histogram[256 + rgb[i * 3 + 1]]++;
            histogram[512 + rgb[i * 3 + 2]]++;
        }

        var target = (int)(pixels * WhiteFraction);
        var white = 0.0;
        for (var channel = 0; channel < 3; channel++)
        {
            var total = 0;
            for (var value = 255; value >= 0; value--)
            {
                total += histogram[channel * 256 + value];
                if (total <= target)
                    continue;
                white = Math.Max(white, Linear(value));
                break;
            }
        }

        if (white <= 0)
            return 1;
        var full = Math.Min(MaxGain, 1 / white);
        return Math.Min(full, Math.Max(1, white / NoiseFloor));
    }

    /// <summary>A BT.709 encoded value back to linear light (the curve LibRaw wrote its 8-bit pixels with).</summary>
    private static double Linear(int value)
    {
        var v = value / 255.0;
        return v < 0.081 ? v / 4.5 : Math.Pow((v + 0.099) / 1.099, 1 / 0.45);
    }
}
