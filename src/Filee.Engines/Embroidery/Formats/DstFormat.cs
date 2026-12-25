// Tajima DST reader and writer.

using static Filee.Engines.Embroidery.EmbroideryHelpers;

namespace Filee.Engines.Embroidery.Formats;

/// <summary>Tajima DST: 512-byte text header plus 3-byte balanced-ternary stitch records.</summary>
internal static class DstFormat
{
    public static EmbroideryPattern Read(byte[] data)
    {
        if (data.Length < 512 || data[0] != 'L' || data[1] != 'A' || data[2] != ':')
            throw new InvalidDataException("The file isn't a Tajima DST embroidery design (it has no \"LA:\" header).");
        var metadata = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        var threads = new List<EmbroideryThread>();
        ParseDstHeader(data, metadata, threads);
        var buf = new EmbroideryStitchBuffer(Math.Max(1000, ((data.Length - 512) / 3 + 1) * 11 / 10));
        DstStitches.ParseStitches(data, buf);
        return new EmbroideryPattern(buf.ToArray(), buf.Count, threads, metadata);
    }

    public static byte[] Write(EmbroideryPattern pattern, string? variant = null)
    {
        var buf = new EmbroideryByteWriter(8192);
        EmbroideryWriterHelpers.WriteDstHeader(buf, pattern);
        DstStitches.WriteStitches(buf, pattern.Stitches, pattern.StitchCount);
        EmbroideryWriterHelpers.PatchDstStitchCount(buf, (buf.Position - 512) / 3);
        return buf.ToArray();
    }
}
