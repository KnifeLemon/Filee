// Reads and writes INB embroidery files.

using static Filee.Engines.Embroidery.EmbroideryHelpers;

namespace Filee.Engines.Embroidery.Formats;

/// <summary>INB stores three-byte displacement records after a fixed 0x2000 header.</summary>
internal static class InbFormat
{
    private const int HeaderSize = 0x2000;
    private const int MaxDelta = 255;

    public static EmbroideryPattern Read(byte[] data)
    {
        if (data.Length < HeaderSize + 3)
            throw new InvalidDataException("INB file too short.");
        var stitches = new EmbroideryStitchBuffer(Math.Max(1000, (int)Math.Ceiling((data.Length - HeaderSize) / 3.0 * 1.1)));
        var pos = HeaderSize;
        int x = 0, y = 0;
        var ended = false;
        while (pos + 2 < data.Length)
        {
            int dx = data[pos];
            var dy = -data[pos + 1];
            var ctrl = data[pos + 2];
            pos += 3;
            if ((ctrl & ~0x67) != 0)
                throw new InvalidDataException("INB: unknown control record.");
            if ((ctrl & 0x20) != 0)
                dy = -dy;
            if ((ctrl & 0x40) != 0)
                dx = -dx;
            var cmd = ctrl & 0x0f;
            if (cmd == 0x04)
            {
                ended = true;
                break;
            }
            if (cmd is 0x00 or 0x01 or 0x02)
            {
                x += dx;
                y += dy;
                stitches.Push(x, y, cmd switch
                {
                    0x00 => EmbroideryCommand.Stitch,
                    0x01 => EmbroideryCommand.ColorChange,
                    _ => EmbroideryCommand.Jump,
                });
                continue;
            }
            throw new InvalidDataException("INB: unknown control record.");
        }
        if (!ended)
            throw new InvalidDataException("INB: end record is missing.");
        stitches.Push(x, y, EmbroideryCommand.End);
        return new EmbroideryPattern(stitches.ToArray(), stitches.Count);
    }

    // Record [dx, dy, ctrl] starts at 0x200 with sign bits in ctrl.
    public static byte[] Write(EmbroideryPattern pattern, string? variant = null)
    {
        var buf = new EmbroideryByteWriter(16384);
        buf.WritePadding(HeaderSize);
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
                    var finalCmd = command == EmbroideryCommand.Stitch ? 0x00 : 0x02;
                    while (Math.Abs(dx) > MaxDelta || Math.Abs(dy) > MaxDelta)
                    {
                        var px = Math.Clamp(dx, -MaxDelta, MaxDelta);
                        var py = Math.Clamp(dy, -MaxDelta, MaxDelta);
                        WriteRecord(buf, px, py, 0x02);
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
                    buf.WriteBytes([0x00, 0x00, 0x01]);
                    break;
                case EmbroideryCommand.End:
                    buf.WriteBytes([0x00, 0x00, 0x04]);
                    return buf.ToArray();
            }
        }
        buf.WriteBytes([0x00, 0x00, 0x04]);

        // Fallback end marker when no End command was present.
        return buf.ToArray();
    }

    private static void WriteRecord(EmbroideryByteWriter buf, int dx, int dy, int cmd)
    {
        var ctrl = cmd;
        if (dx < 0)
            ctrl |= 0x40;

        // Bit 0x20 flips the default negative Y to positive.
        if (dy >= 0)
            ctrl |= 0x20;
        buf.WriteU8(Math.Abs(dx));
        buf.WriteU8(Math.Abs(dy));
        buf.WriteU8(ctrl);
    }
}
