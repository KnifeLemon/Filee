// Reads and writes ZSK DSZ embroidery files.

using static Filee.Engines.Embroidery.EmbroideryHelpers;

namespace Filee.Engines.Embroidery.Formats;

/// <summary>DSZ pairs a DST header with signed displacement records.</summary>
internal static class DszFormat
{
    private const int HeaderSize = 512;

    public static EmbroideryPattern Read(byte[] data)
    {
        if (data.Length < HeaderSize)
            throw new InvalidDataException("DSZ file too short.");
        var metadata = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        var threads = new List<EmbroideryThread>();
        var stitches = new EmbroideryStitchBuffer(Math.Max(1000, (int)Math.Ceiling((data.Length - HeaderSize) / 3.0 * 1.1)));
        ParseDstHeader(data, metadata, threads);
        DszStitches.ParseStitches(data, stitches, HeaderSize, requireEnd: true);
        return new EmbroideryPattern(stitches.ToArray(), stitches.Count, threads, metadata);
    }

    public static byte[] Write(EmbroideryPattern pattern, string? variant = null)
    {
        var buf = new EmbroideryByteWriter(8192);
        EmbroideryWriterHelpers.WriteDstHeader(buf, pattern);
        DszStitches.WriteStitches(buf, pattern.Stitches, pattern.StitchCount);
        EmbroideryWriterHelpers.PatchDstStitchCount(buf, (buf.Position - HeaderSize) / 3);
        return buf.ToArray();
    }
}
