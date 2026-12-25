// Reads and writes EXY embroidery files (DST stitch records at offset 0x100).

using static Filee.Engines.Embroidery.EmbroideryHelpers;

namespace Filee.Engines.Embroidery.Formats;

/// <summary>EXY uses DST records after a zero-filled 256-byte header.</summary>
internal static class ExyFormat
{
    private const int HeaderSize = 0x100;

    public static EmbroideryPattern Read(byte[] data)
    {
        RequireZeroHeader(data, HeaderSize);
        var stitches = new EmbroideryStitchBuffer(Math.Max(1000, (int)Math.Ceiling((data.Length - HeaderSize) / 3.0 * 1.1)));
        DstStitches.ParseStitches(data, stitches, HeaderSize, requireEnd: true);
        return new EmbroideryPattern(stitches.ToArray(), stitches.Count);
    }

    public static byte[] Write(EmbroideryPattern pattern, string? variant = null)
    {
        var buf = new EmbroideryByteWriter(4096);
        buf.WritePadding(HeaderSize);
        DstStitches.WriteStitches(buf, pattern.Stitches, pattern.StitchCount);
        return buf.ToArray();
    }
}
