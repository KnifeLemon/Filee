// Reads and writes Melco EXP embroidery files.

using static Filee.Engines.Embroidery.EmbroideryHelpers;

namespace Filee.Engines.Embroidery.Formats;

/// <summary>EXP is a headerless stream of signed two-byte stitch displacements.</summary>
internal static class ExpFormat
{
    public static EmbroideryPattern Read(byte[] data)
    {
        var stitches = new EmbroideryStitchBuffer(Math.Max(1000, (int)Math.Ceiling(data.Length / 2.0 * 1.1)));
        ExpStitches.ParseStitches(data, stitches);
        return new EmbroideryPattern(stitches.ToArray(), stitches.Count);
    }

    public static byte[] Write(EmbroideryPattern pattern, string? variant = null)
    {
        var buf = new EmbroideryByteWriter(4096);
        ExpStitches.WriteStitches(buf, pattern.Stitches, pattern.StitchCount);
        return buf.ToArray();
    }
}
