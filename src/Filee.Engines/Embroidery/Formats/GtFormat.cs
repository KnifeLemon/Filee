// Reads and writes Gold Thread GT embroidery files (DSZ records at offset 0x200).

using static Filee.Engines.Embroidery.EmbroideryHelpers;

namespace Filee.Engines.Embroidery.Formats;

/// <summary>GT uses the ZSK stitch codec after a zero-filled 512-byte header.</summary>
internal static class GtFormat
{
    private const int HeaderSize = 0x200;

    public static EmbroideryPattern Read(byte[] data)
    {
        RequireZeroHeader(data, HeaderSize);
        var stitches = new EmbroideryStitchBuffer(Math.Max(1000, (int)Math.Ceiling((data.Length - HeaderSize) / 3.0 * 1.1)));
        DszStitches.ParseStitches(data, stitches, HeaderSize, requireEnd: true);
        return new EmbroideryPattern(stitches.ToArray(), stitches.Count);
    }

    public static byte[] Write(EmbroideryPattern pattern, string? variant = null)
    {
        var buf = new EmbroideryByteWriter(4096);
        buf.WritePadding(HeaderSize);
        DszStitches.WriteStitches(buf, pattern.Stitches, pattern.StitchCount);
        return buf.ToArray();
    }
}
