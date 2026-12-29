// Reads and writes Brother PHC embroidery files.

using static Filee.Engines.Embroidery.EmbroideryHelpers;

namespace Filee.Engines.Embroidery.Formats;

/// <summary>PHC uses a two-byte stitch offset at 0x30 and PEC palette indices at 0x4F.</summary>
internal static class PhcFormat
{
    public static EmbroideryPattern Read(byte[] data)
    {
        if (data.Length < 0x50)
            throw new InvalidDataException("PHC file too short.");
        var palette = EmbroideryPalettes.Pec;
        var metadata = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        var colorCount = ReadU16LE(data, 0x4d);
        if (colorCount > 256 || colorCount > data.Length - 0x4f)
            throw new InvalidDataException("PHC: invalid colour table.");
        var threads = new List<EmbroideryThread>();
        var pos = 0x4f;
        for (var i = 0; i < colorCount; i++)
        {
            var index = ReadU8(data, pos) % palette.Length;
            threads.Add(palette[index] ?? new EmbroideryThread("#000000", "Unknown"));
            pos++;
        }
        var pecAdd = ReadU8(data, 0x2b);
        var seekPos = (int)(ReadU16LE(data, 0x30) + pecAdd);
        if (seekPos < pos || seekPos > data.Length - 2)
            throw new InvalidDataException("PHC: pointer chain out of bounds.");
        var bytesInSection = ReadU16LE(data, seekPos);
        seekPos += 2 + bytesInSection;
        if (seekPos > data.Length - 14)
            throw new InvalidDataException("PHC: pointer chain out of bounds.");
        var bytesInSection2 = CheckedCount(ReadU32LE(data, seekPos), data.Length - seekPos - 4 - 10);
        seekPos += 4 + bytesInSection2 + 10;
        if (seekPos >= data.Length)
            throw new InvalidDataException("PHC: pointer chain out of bounds.");
        var colorCount2 = ReadU8(data, seekPos);
        if (colorCount2 != colorCount)
            throw new InvalidDataException("PHC: colour counts do not match.");
        seekPos += 1 + colorCount2 + 0x1d;
        if (seekPos >= data.Length)
            throw new InvalidDataException("PHC: stitch block out of bounds.");
        var stitches = new EmbroideryStitchBuffer();
        EmbroideryPecCore.ParseStitches(data, seekPos, stitches, requireEnd: true);
        EmbroideryPecCore.InterpolateDuplicateColorAsStop(stitches, threads);
        return new EmbroideryPattern(stitches.ToArray(), stitches.Count, threads, metadata);
    }

    // The pointer chain and colour table precede PEC stitch records at a 4-byte boundary.
    public static byte[] Write(EmbroideryPattern pattern, string? variant = null)
    {
        var buf = new EmbroideryByteWriter();
        buf.WritePadding(0x2b);
        buf.WriteU8(0);
        buf.WritePadding(0x30 - 0x2c);
        buf.WriteU16LE(0);
        buf.WritePadding(Math.Max(0, 0x4d - buf.Position));

        // Palette indices at 0x4F feed the pointer chain to the PEC stitch block.
        var colorCount = pattern.Threads.Count;
        buf.WriteU16LE(colorCount);
        foreach (var thread in pattern.Threads)
            buf.WriteU8(EmbroideryWriterHelpers.NearestPaletteIndex(thread, EmbroideryPalettes.Pec, 1));
        var startChainOffset = (buf.Position + 3) / 4 * 4;
        buf.WritePadding(startChainOffset - buf.Position);
        buf.PatchU16LE(0x30, startChainOffset);
        buf.WriteU16LE(0);
        buf.WriteU32LE(0);
        buf.WritePadding(10);
        buf.WriteU8(colorCount);
        buf.WritePadding(colorCount);
        buf.WritePadding(0x1d);
        EmbroideryPecCore.WriteStitches(buf, pattern);
        return buf.ToArray();
    }
}
