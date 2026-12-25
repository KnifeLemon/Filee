// Reads and writes Janome SEW embroidery files.

using static Filee.Engines.Embroidery.EmbroideryHelpers;

namespace Filee.Engines.Embroidery.Formats;

/// <summary>SEW stores a U16LE palette index table before stitches at fixed offset 0x1D78.</summary>
internal static class SewFormat
{
    private const int StitchOffset = 0x1d78;
    private const int MaxDelta = 127;

    public static EmbroideryPattern Read(byte[] data)
    {
        if (data.Length < StitchOffset + 2 || (data.Length - StitchOffset) % 2 != 0)
            throw new InvalidDataException("SEW file too short for stitch data.");
        var threads = new List<EmbroideryThread>();
        var colorCount = ReadU16LE(data, 0);
        if (colorCount is 0 or > (StitchOffset - 2) / 2)
            throw new InvalidDataException("SEW: invalid colour count.");
        var pos = 2;
        for (var i = 0; i < colorCount; i++)
        {
            var index = ReadU16LE(data, pos) % EmbroideryPalettes.Sew.Length;
            pos += 2;
            threads.Add(EmbroideryPalettes.Sew[index]);
        }

        var stitches = new EmbroideryStitchBuffer(50000);
        pos = StitchOffset;
        int absX = 0, absY = 0;
        while (pos + 1 < data.Length)
        {
            var b0 = data[pos];
            var b1 = data[pos + 1];
            pos += 2;
            if (b0 != 0x80)
            {
                absX += (sbyte)b0;
                absY -= (sbyte)b1;
                stitches.Push(absX, absY, EmbroideryCommand.Stitch);
                continue;
            }
            if (pos + 1 >= data.Length)
                throw new InvalidDataException("SEW: truncated control record.");
            var p0 = data[pos];
            var p1 = data[pos + 1];
            pos += 2;
            if (b1 == 0x01)
            {
                stitches.Push(absX, absY, EmbroideryCommand.ColorChange);
                continue;
            }
            if (b1 is 0x02 or 0x04 or 0x10)
            {
                absX += (sbyte)p0;
                absY -= (sbyte)p1;
                stitches.Push(absX, absY, b1 == 0x10 ? EmbroideryCommand.Stitch : EmbroideryCommand.Jump);
                continue;
            }
            throw new InvalidDataException("SEW: unknown control record.");
        }
        stitches.Push(absX, absY, EmbroideryCommand.End);
        return new EmbroideryPattern(stitches.ToArray(), stitches.Count, threads);
    }

    // The 0x1D78 stitch offset follows the U16LE palette index table.
    public static byte[] Write(EmbroideryPattern pattern, string? variant = null)
    {
        var buf = new EmbroideryByteWriter(StitchOffset + pattern.StitchCount * 4);
        buf.WriteU16LE(pattern.Threads.Count);
        foreach (var thread in pattern.Threads)
            buf.WriteU16LE(EmbroideryWriterHelpers.NearestPaletteIndex(thread, EmbroideryPalettes.Sew));
        buf.WritePadding(Math.Max(0, StitchOffset - buf.Position));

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
                case EmbroideryCommand.Trim:
                case EmbroideryCommand.SequinMode:
                case EmbroideryCommand.End:
                    break;
                case EmbroideryCommand.Stitch:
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
                    buf.WriteS8(dx);
                    buf.WriteS8(-dy);
                    break;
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
                    if (dx != 0 || dy != 0 || command == EmbroideryCommand.SequinEject)
                        WriteJump(buf, dx, dy);
                    break;
                case EmbroideryCommand.ColorChange:
                case EmbroideryCommand.Stop:
                    if (dx != 0 || dy != 0)
                    {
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
                        WriteJump(buf, dx, dy);
                    }
                    buf.WriteBytes([0x80, 0x01, 0x00, 0x00]);
                    break;
            }
        }
        return buf.ToArray();
    }

    // 0x80 0x02 prefixes signed jump deltas with negated Y.
    private static void WriteJump(EmbroideryByteWriter buf, int dx, int dy)
    {
        buf.WriteBytes([0x80, 0x02]);
        buf.WriteS8(dx);

        // Y is negated relative to the internal pattern axes.
        buf.WriteS8(-dy);

        // The 0x02 control selects an unstitched jump.
    }
}
