// Reads and writes Brother PHB embroidery files.

using static Filee.Engines.Embroidery.EmbroideryHelpers;

namespace Filee.Engines.Embroidery.Formats;

/// <summary>PHB stores PEC palette indices at 0x73 and reaches the stitches via a pointer chain.</summary>
internal static class PhbFormat
{
    public static EmbroideryPattern Read(byte[] data)
    {
        if (data.Length < 0x73)
            throw new InvalidDataException("PHB file too short.");
        var palette = EmbroideryPalettes.Pec;
        var metadata = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        var colorCount = ReadU16LE(data, 0x71);
        if (colorCount > 256 || colorCount > data.Length - 0x73)
            throw new InvalidDataException("PHB: invalid colour table.");
        var threads = new List<EmbroideryThread>();
        var pos = 0x73;
        for (var i = 0; i < colorCount; i++)
        {
            var idx = ReadU8(data, pos) % palette.Length;
            threads.Add(palette[idx] ?? new EmbroideryThread("#000000", "Unknown"));
            pos++;
        }
        var rel1 = CheckedOffset(ReadU32LE(data, 0x54), data.Length - 0x52);
        var fileOffset = 0x52 + rel1;
        if (fileOffset < pos || fileOffset > data.Length - 4)
            throw new InvalidDataException("PHB: pointer chain out of bounds.");
        var rel2 = CheckedOffset(ReadU32LE(data, fileOffset), data.Length - fileOffset - 2);
        fileOffset += rel2 + 2;
        if (fileOffset > data.Length - 4)
            throw new InvalidDataException("PHB: pointer chain out of bounds.");
        var rel3 = CheckedOffset(ReadU32LE(data, fileOffset), data.Length - fileOffset);
        fileOffset += rel3;
        if (fileOffset > data.Length - 15)
            throw new InvalidDataException("PHB: pointer chain out of bounds.");
        var colorCount2 = ReadU8(data, fileOffset + 14);
        if (colorCount2 != colorCount)
            throw new InvalidDataException("PHB: colour counts do not match.");
        var pecOffset = fileOffset + 15 + colorCount2 + 0x15;
        if (pecOffset >= data.Length)
            throw new InvalidDataException("PHB: stitch block out of bounds.");
        var stitches = new EmbroideryStitchBuffer();
        EmbroideryPecCore.ParseStitches(data, pecOffset, stitches, requireEnd: true);
        EmbroideryPecCore.InterpolateDuplicateColorAsStop(stitches, threads);
        return new EmbroideryPattern(stitches.ToArray(), stitches.Count, threads, metadata);
    }

    public static byte[] Write(EmbroideryPattern pattern, string? variant = null)
    {
        var buf = new EmbroideryByteWriter();
        buf.WritePadding(0x71);
        var colorCount = pattern.Threads.Count;
        buf.WriteU16LE(colorCount);
        foreach (var thread in pattern.Threads)
            buf.WriteU8(EmbroideryWriterHelpers.NearestPaletteIndex(thread, EmbroideryPalettes.Pec, 1));
        var startChainOffset = (buf.Position + 3) / 4 * 4;
        buf.WritePadding(startChainOffset - buf.Position);
        buf.PatchU32LE(0x54, startChainOffset - 0x52);
        buf.WriteU32LE(4);
        buf.WriteU16LE(0);
        buf.WriteU32LE(4);
        buf.WritePadding(14);
        buf.WriteU8(colorCount);
        buf.WritePadding(colorCount);
        buf.WritePadding(21);

        // Pointer B stays at 4 so the reader reaches the colour count and PEC stream.
        EmbroideryPecCore.WriteStitches(buf, pattern);
        return buf.ToArray();
    }
}
