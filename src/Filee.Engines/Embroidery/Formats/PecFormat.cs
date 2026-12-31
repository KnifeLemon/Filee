// Reads and writes standalone Brother PEC embroidery files.

using static Filee.Engines.Embroidery.EmbroideryHelpers;

namespace Filee.Engines.Embroidery.Formats;

/// <summary>PEC stores a "#PEC0001" signature, colour table and PEC stitch records.</summary>
internal static class PecFormat
{
    public static EmbroideryPattern Read(byte[] data)
    {
        if (ReadString(data, 0, 8) != "#PEC0001")
            throw new InvalidDataException("Not a Brother PEC embroidery design.");
        var metadata = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        var threads = new List<EmbroideryThread>();
        var stitches = new EmbroideryStitchBuffer();
        ParsePecBlock(data, 8, metadata, threads, stitches);
        EmbroideryPecCore.InterpolateDuplicateColorAsStop(stitches, threads);
        return new EmbroideryPattern(stitches.ToArray(), stitches.Count, threads, metadata);
    }

    public static byte[] Write(EmbroideryPattern pattern, string? variant = null)
    {
        var buf = new EmbroideryByteWriter(131072);
        buf.WriteString("#PEC0001");
        var name = pattern.Name.Length > 8 ? pattern.Name[..8] : pattern.Name;
        EmbroideryPecCore.WriteHeader(buf, name, pattern.Threads);
        EmbroideryPecCore.WriteBlock(buf, pattern);
        EmbroideryPecCore.WriteGraphics(buf, pattern.Threads.Count);
        return buf.ToArray();
    }

    private static void ParsePecBlock(
        byte[] data,
        int offset,
        Dictionary<string, string?> metadata,
        List<EmbroideryThread> loadedThreads,
        EmbroideryStitchBuffer stitches)
    {
        offset += 3;
        var label = ReadString(data, offset, 16).Trim();
        if (label.Length > 0)
            metadata["name"] = label;
        offset += 16 + 0x0f + 2 + 0x0c;
        var colorChanges = ReadU8(data, offset);
        offset += 1;
        var countColors = colorChanges + 1;
        var colorBytes = data.AsSpan(offset, Math.Min(countColors, data.Length - offset));
        offset += countColors;
        MapPecColors(colorBytes, loadedThreads);
        offset += 0x1d0 - colorChanges + 3 + 0x0b;
        EmbroideryPecCore.ParseStitches(data, offset, stitches);
    }

    // Standalone PEC files resolve colour indices directly through Brother's chart.
    private static void MapPecColors(ReadOnlySpan<byte> colorBytes, List<EmbroideryThread> loadedThreads)
    {
        var palette = EmbroideryPalettes.Pec;
        loadedThreads.Clear();
        foreach (var b in colorBytes)
        {
            var entry = palette[b % palette.Length];
            loadedThreads.Add(entry ?? new EmbroideryThread("#000000", "Unknown"));
        }
    }
}
