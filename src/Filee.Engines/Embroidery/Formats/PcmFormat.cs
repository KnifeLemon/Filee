// Reads and writes Pfaff PCM embroidery files.

using static Filee.Engines.Embroidery.EmbroideryHelpers;

namespace Filee.Engines.Embroidery.Formats;

/// <summary>PCM stores a 16-slot big-endian palette and absolute 24-bit stitch records.</summary>
internal static class PcmFormat
{
    private const int ColorSlots = 16;

    private static readonly EmbroideryThread[] Palette =
    [
        new("#000000", "PCM Color 1"), new("#000080", "PCM Color 2"), new("#0000FF", "PCM Color 3"),
        new("#008080", "PCM Color 4"), new("#00FFFF", "PCM Color 5"), new("#800080", "PCM Color 6"),
        new("#FF00FF", "PCM Color 7"), new("#800000", "PCM Color 8"), new("#FF0000", "PCM Color 9"),
        new("#008000", "PCM Color 10"), new("#00FF00", "PCM Color 11"), new("#808000", "PCM Color 12"),
        new("#FFFF00", "PCM Color 13"), new("#808080", "PCM Color 14"), new("#C0C0C0", "PCM Color 15"),
        new("#FFFFFF", "PCM Color 16"),
    ];

    public static EmbroideryPattern Read(byte[] data)
    {
        if (data.Length < 4 + ColorSlots * 2 + 2 + 9 || data[0] != 0 || data[1] != 0)
            throw new InvalidDataException("PCM: invalid header.");
        var pos = 2;
        var colorCount = ReadU16BE(data, pos);
        pos += 2;
        if (colorCount != ColorSlots)
            throw new InvalidDataException("PCM: invalid colour count.");
        var rawThreads = new List<EmbroideryThread>();
        for (var i = 0; i < colorCount; i++)
        {
            var index = ReadU16BE(data, pos);
            pos += 2;
            rawThreads.Add(Palette[index % Palette.Length]);
        }
        pos += 2;
        if ((data.Length - pos) % 9 != 0)
            throw new InvalidDataException("PCM: invalid record stream.");

        var stitches = new EmbroideryStitchBuffer(Math.Max(1000, (data.Length - pos) / 9 + 8));
        var colorChangeCount = 0;
        double x = 0, y = 0;
        var hasStitches = false;
        while (pos + 8 < data.Length)
        {
            var rawX = ReadS24BE(data, pos) * PcScale;
            if (data[pos + 3] != 0)
                throw new InvalidDataException("PCM: invalid record padding.");
            pos += 4;
            var rawY = -(ReadS24BE(data, pos) * PcScale);
            if (data[pos + 3] != 0)
                throw new InvalidDataException("PCM: invalid record padding.");
            pos += 4;
            var ctrl = data[pos++];
            if (ctrl == 0x00)
            {
                x = rawX;
                y = rawY;
                stitches.Push(x, y, EmbroideryCommand.Stitch);
                hasStitches = true;
                continue;
            }
            if (ctrl == 0x01)
            {
                stitches.Push(x, y, EmbroideryCommand.ColorChange);
                colorChangeCount++;
                continue;
            }
            if (ctrl == 0x04)
            {
                x = rawX;
                y = rawY;
                stitches.Push(x, y, EmbroideryCommand.Jump);
                continue;
            }
            throw new InvalidDataException("PCM: unknown control record.");
        }
        if (!hasStitches)
            throw new InvalidDataException("PCM: no stitch records found.");
        stitches.Push(x, y, EmbroideryCommand.End);
        return new EmbroideryPattern(stitches.ToArray(), stitches.Count, rawThreads.Take(Math.Max(1, colorChangeCount + 1)).ToList());
    }

    // Sixteen U16BE palette indices precede big-endian 24-bit absolute records.
    public static byte[] Write(EmbroideryPattern pattern, string? variant = null)
    {
        var buf = new EmbroideryByteWriter(4 + ColorSlots * 2 + 2 + pattern.StitchCount * 9);
        buf.WriteU8(0x00);
        buf.WriteU8(0x00);
        buf.WriteU16BE(ColorSlots);
        for (var i = 0; i < ColorSlots; i++)
            buf.WriteU16BE(i < pattern.Threads.Count ? EmbroideryWriterHelpers.NearestPaletteIndex(pattern.Threads[i], Palette) : 0);

        var validStitches = 0;
        for (var i = 0; i < pattern.StitchCount; i++)
            if ((EmbroideryCommand)pattern.Stitches[i * StitchStride + 2] is not (EmbroideryCommand.End or EmbroideryCommand.SequinMode))
                validStitches++;
        buf.WriteU16BE(validStitches);

        for (var i = 0; i < pattern.StitchCount; i++)
        {
            var idx = i * StitchStride;
            var x = pattern.Stitches[idx];
            var y = pattern.Stitches[idx + 1];
            var command = (EmbroideryCommand)pattern.Stitches[idx + 2];
            if (command is EmbroideryCommand.End or EmbroideryCommand.SequinMode)
                continue;
            var px = RoundInt(x / PcScale);
            var py = RoundInt(-y / PcScale);
            var ctrl = command switch
            {
                EmbroideryCommand.ColorChange or EmbroideryCommand.Stop => 0x01,
                EmbroideryCommand.Jump or EmbroideryCommand.Trim or EmbroideryCommand.SequinEject => 0x04,
                _ => 0x00,
            };

            // Layout is x24, pad, y24, pad, ctrl with absolute scaled coordinates.
            buf.WriteU24BE(EmbroideryWriterHelpers.EncodeSigned24(px));
            buf.WriteU8(0x00);
            buf.WriteU24BE(EmbroideryWriterHelpers.EncodeSigned24(py));
            buf.WriteU8(0x00);
            buf.WriteU8(ctrl);
        }
        return buf.ToArray();
    }
}
