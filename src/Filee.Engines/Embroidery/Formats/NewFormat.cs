// Reads and writes NEW embroidery files.

using static Filee.Engines.Embroidery.EmbroideryHelpers;

namespace Filee.Engines.Embroidery.Formats;

/// <summary>NEW stores three-byte records after a two-byte skip with sign bits in ctrl.</summary>
internal static class NewFormat
{
    private const int Skip = 2;
    private const int MaxDelta = 255;

    public static EmbroideryPattern Read(byte[] data)
    {
        if (data.Length < Skip + 3 || (data.Length - Skip) % 3 != 0 || data[0] != 0 || data[1] != 0)
            throw new InvalidDataException("NEW: invalid record stream.");
        var stitches = new EmbroideryStitchBuffer(Math.Max(1000, (data.Length - Skip) / 3 + 8));
        var pos = Skip;
        int x = 0, y = 0;
        var ended = false;
        while (pos + 2 < data.Length)
        {
            int dx = data[pos];
            int dy = -data[pos + 1];
            var ctrl = data[pos + 2];
            pos += 3;
            if ((ctrl & ~0x77) != 0 || (ctrl & 0x1f) is not (0x00 or 0x01 or 0x02 or 0x11))
                throw new InvalidDataException("NEW: unknown control record.");
            if ((ctrl & 0x40) != 0)
                dx = -dx;
            if ((ctrl & 0x20) != 0)
                dy = -dy;
            var cmd = ctrl & 0x1f;
            if (cmd == 0x11)
            {
                ended = true;
                break;
            }
            if (cmd == 0x02)
            {
                stitches.Push(x, y, EmbroideryCommand.ColorChange);
                continue;
            }
            x += dx;
            y += dy;
            stitches.Push(x, y, (cmd & 0x01) != 0 ? EmbroideryCommand.Jump : EmbroideryCommand.Stitch);
        }
        if (!ended)
            throw new InvalidDataException("NEW: end record is missing.");
        stitches.Push(x, y, EmbroideryCommand.End);
        return new EmbroideryPattern(stitches.ToArray(), stitches.Count);
    }

    // Sign flags travel in ctrl; magnitudes cap at 255 per axis.
    public static byte[] Write(EmbroideryPattern pattern, string? variant = null)
    {
        var buf = new EmbroideryByteWriter(4096);
        buf.WritePadding(Skip);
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
                    var finalCmd = command == EmbroideryCommand.Stitch ? 0x00 : 0x01;
                    while (Math.Abs(dx) > MaxDelta || Math.Abs(dy) > MaxDelta)
                    {
                        var px = Math.Clamp(dx, -MaxDelta, MaxDelta);
                        var py = Math.Clamp(dy, -MaxDelta, MaxDelta);
                        WriteRecord(buf, px, py, 0x01);
                        dx -= px;
                        dy -= py;
                    }
                    if (command != EmbroideryCommand.Jump || dx != 0 || dy != 0)
                        WriteRecord(buf, dx, dy, finalCmd);
                    break;
                case EmbroideryCommand.Trim:
                case EmbroideryCommand.SequinMode:
                    break;
                case EmbroideryCommand.ColorChange:
                case EmbroideryCommand.Stop:
                    buf.WriteBytes([0x00, 0x00, 0x02]);
                    break;

                // 0x00 0x00 0x11 ends the design.
                case EmbroideryCommand.End:
                    buf.WriteBytes([0x00, 0x00, 0x11]);
                    return buf.ToArray();
            }
        }
        buf.WriteBytes([0x00, 0x00, 0x11]);
        return buf.ToArray();
    }

    private static void WriteRecord(EmbroideryByteWriter buf, int dx, int dy, int cmd)
    {
        var ctrl = cmd;
        if (dx < 0)
            ctrl |= 0x40;
        if (dy >= 0)
            ctrl |= 0x20;
        buf.WriteU8(Math.Abs(dx));
        buf.WriteU8(Math.Abs(dy));

        // Bit 0x40 negates X; bit 0x20 flips the default negative Y.
        buf.WriteU8(ctrl);
    }
}
