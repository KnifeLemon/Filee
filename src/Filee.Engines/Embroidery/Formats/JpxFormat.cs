// Reads and writes Janome JPX embroidery files.

using static Filee.Engines.Embroidery.EmbroideryHelpers;

namespace Filee.Engines.Embroidery.Formats;

/// <summary>JPX pairs a JEF colour index table with two-byte control-prefixed stitch records.</summary>
internal static class JpxFormat
{
    private const int ColorCountOffset = 0x20;
    private const int ColorIndexStart = 0x3c;
    private const int MaxThreadCount = 256;
    private const int MaxDelta = 127;

    public static EmbroideryPattern Read(byte[] data)
    {
        if (data.Length < ColorCountOffset + 4)
            throw new InvalidDataException("JPX file too short.");
        var stitchStart = CheckedOffset(ReadU32LE(data, 0), data.Length);
        if (stitchStart < ColorIndexStart)
            throw new InvalidDataException("JPX: invalid stitch data offset.");
        var colorCount = CheckedCount(ReadU32LE(data, ColorCountOffset), 256);
        var available = Math.Max(0, (data.Length - ColorIndexStart) / 4);
        var safeCount = Math.Min(Math.Min(colorCount, available), MaxThreadCount);
        var threads = new List<EmbroideryThread>();
        for (var i = 0; i < safeCount; i++)
        {
            var paletteIdx = (int)(ReadU32LE(data, ColorIndexStart + i * 4) % (uint)EmbroideryPalettes.Jef.Length);
            var entry = EmbroideryPalettes.Jef[paletteIdx];
            threads.Add(new EmbroideryThread(entry?.Color ?? "#000000", entry?.Name ?? $"JPX Color {i + 1}"));
        }
        var stitches = new EmbroideryStitchBuffer(Math.Max(1000, (int)Math.Ceiling((data.Length - stitchStart) / 2.0 * 1.1)));
        var pos = stitchStart;
        int x = 0, y = 0;
        while (pos + 1 < data.Length)
        {
            var b0 = data[pos];
            var b1 = data[pos + 1];
            pos += 2;
            if (b0 != 0x80)
            {
                x += (sbyte)b0;
                y -= (sbyte)b1;
                stitches.Push(x, y, EmbroideryCommand.Stitch);
                continue;
            }
            if (pos + 1 >= data.Length)
                break;
            var dx = (sbyte)data[pos];
            var dy = (sbyte)data[pos + 1];
            pos += 2;
            if (b1 == 0x02)
            {
                x += dx;
                y -= dy;
                stitches.Push(x, y, EmbroideryCommand.Jump);
                continue;
            }
            if (b1 == 0x01)
            {
                stitches.Push(x, y, EmbroideryCommand.ColorChange);
                if (dx != 0 || dy != 0)
                {
                    x += dx;
                    y -= dy;
                    stitches.Push(x, y, EmbroideryCommand.Jump);
                }
                continue;
            }
            break;
        }
        stitches.Push(x, y, EmbroideryCommand.End);
        return new EmbroideryPattern(stitches.ToArray(), stitches.Count, threads);
    }

    // Header stores JEF palette indices at 0x3C followed by two-byte stitch tokens.
    public static byte[] Write(EmbroideryPattern pattern, string? variant = null)
    {
        var buf = new EmbroideryByteWriter(4096);
        var colorCount = Math.Max(1, pattern.Threads.Count);
        var stitchStart = ColorIndexStart + colorCount * 4;
        buf.WriteU32LE(stitchStart);
        buf.WritePadding(ColorCountOffset - 4);
        buf.WriteU32LE(colorCount);
        buf.WritePadding(ColorIndexStart - ColorCountOffset - 4);
        for (var c = 0; c < colorCount; c++)
        {
            var thread = c < pattern.Threads.Count ? pattern.Threads[c] : new EmbroideryThread("#000000", "Black");
            buf.WriteU32LE(EmbroideryWriterHelpers.NearestPaletteIndex(thread, EmbroideryPalettes.Jef, 1));
        }
        int xx = 0, yy = 0;
        for (var i = 0; i < pattern.StitchCount; i++)
        {
            var idx = i * StitchStride;
            var x = RoundInt(pattern.Stitches[idx]);
            var y = RoundInt(pattern.Stitches[idx + 1]);
            var command = (EmbroideryCommand)pattern.Stitches[idx + 2];
            var dx = x - xx;
            var dy = y - yy;
            switch (command)
            {
                case EmbroideryCommand.Stitch:
                case EmbroideryCommand.Jump:
                case EmbroideryCommand.SequinEject:
                    xx = x;
                    yy = y;
                    while (Math.Abs(dx) > MaxDelta || Math.Abs(dy) > MaxDelta)
                    {
                        var px = Math.Clamp(dx, -MaxDelta, MaxDelta);
                        var py = Math.Clamp(dy, -MaxDelta, MaxDelta);
                        WriteJump(buf, px, py);
                        dx -= px;
                        dy -= py;
                    }
                    if (command == EmbroideryCommand.Stitch)
                    {
                        buf.WriteS8(dx);
                        buf.WriteS8(-dy);
                    }
                    else if (dx != 0 || dy != 0 || command == EmbroideryCommand.SequinEject)
                    {
                        WriteJump(buf, dx, dy);
                    }
                    break;
                case EmbroideryCommand.Trim:
                case EmbroideryCommand.SequinMode:
                    break;
                case EmbroideryCommand.ColorChange:
                case EmbroideryCommand.Stop:
                    buf.WriteBytes([0x80, 0x01, 0x00, 0x00]);
                    break;
                case EmbroideryCommand.End:
                    buf.WriteBytes([0x80, 0x10, 0x00, 0x00]);
                    return buf.ToArray();
            }
        }
        buf.WriteBytes([0x80, 0x10, 0x00, 0x00]);
        return buf.ToArray();
    }

    // 0x80 0x02 prefixes jumps; 0x80 0x10 ends the stream.
    private static void WriteJump(EmbroideryByteWriter buf, int dx, int dy)
    {
        buf.WriteBytes([0x80, 0x02]);
        buf.WriteS8(dx);
        buf.WriteS8(-dy);
    }
}
