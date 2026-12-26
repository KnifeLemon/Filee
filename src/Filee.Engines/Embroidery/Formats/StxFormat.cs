// Reads and writes Sunstar STX embroidery files.

using static Filee.Engines.Embroidery.EmbroideryHelpers;

namespace Filee.Engines.Embroidery.Formats;

/// <summary>STX stores three U32LE offsets before an EXP-encoded stitch stream.</summary>
internal static class StxFormat
{
    private const int HeaderSize = 0x18;
    private const int StitchOffsetPosition = 0x14;

    public static EmbroideryPattern Read(byte[] data)
    {
        if (data.Length < HeaderSize)
            throw new InvalidDataException("STX file too short.");
        var stitchStart = CheckedOffset(ReadU32LE(data, StitchOffsetPosition), data.Length - 1);
        if (stitchStart < HeaderSize)
            throw new InvalidDataException("STX: invalid stitch offset.");
        var stitches = new EmbroideryStitchBuffer(Math.Max(1000, (int)Math.Ceiling((data.Length - stitchStart) / 2.0 * 1.1)));
        ExpStitches.ParseStitches(data.AsSpan(stitchStart).ToArray(), stitches);
        return new EmbroideryPattern(stitches.ToArray(), stitches.Count);
    }

    public static byte[] Write(EmbroideryPattern pattern, string? variant = null)
    {
        var buf = new EmbroideryByteWriter(4096);
        buf.WritePadding(0x0c);
        buf.WriteU32LE(HeaderSize);
        buf.WriteU32LE(HeaderSize);
        buf.WriteU32LE(HeaderSize);
        ExpStitches.WriteStitches(buf, pattern.Stitches, pattern.StitchCount);
        return buf.ToArray();
    }
}
