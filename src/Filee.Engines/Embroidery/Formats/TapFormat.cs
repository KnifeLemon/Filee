// Reads and writes Happy TAP embroidery files.

using static Filee.Engines.Embroidery.EmbroideryHelpers;

namespace Filee.Engines.Embroidery.Formats;

/// <summary>TAP stores raw DST stitch records from offset zero without a header.</summary>
internal static class TapFormat
{
    public static EmbroideryPattern Read(byte[] data)
    {
        var stitches = new EmbroideryStitchBuffer(Math.Max(1000, (int)Math.Ceiling(data.Length / 3.0 * 1.1)));
        DstStitches.ParseStitches(data, stitches, 0, requireEnd: true);
        return new EmbroideryPattern(stitches.ToArray(), stitches.Count);
    }

    public static byte[] Write(EmbroideryPattern pattern, string? variant = null)
    {
        var buf = new EmbroideryByteWriter(4096);
        DstStitches.WriteStitches(buf, pattern.Stitches, pattern.StitchCount);
        return buf.ToArray();
    }
}
