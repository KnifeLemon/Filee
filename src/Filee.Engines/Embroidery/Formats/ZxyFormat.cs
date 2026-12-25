// Reads and writes Zangs ZXY embroidery files.

using static Filee.Engines.Embroidery.EmbroideryHelpers;

namespace Filee.Engines.Embroidery.Formats;

/// <summary>ZXY stores a three-byte header and signed three-byte relative records.</summary>
internal static class ZxyFormat
{
    private const int MaxDelta = 255;

    public static EmbroideryPattern Read(byte[] data)
    {
        if (data.Length < 3)
            throw new InvalidDataException("ZXY file too short.");
        var pos = 3 + ReadU16BE(data, 1);
        if (pos > data.Length)
            throw new InvalidDataException("ZXY: invalid stitch offset.");
        var stitches = new EmbroideryStitchBuffer(Math.Max(1000, (int)Math.Ceiling((data.Length - pos) / 3.0 * 1.1)));
        int x = 0, y = 0;
        var ended = false;
        while (pos + 2 < data.Length)
        {
            var ctrl = data[pos];
            int dx = data[pos + 1];
            int dy = -data[pos + 2];
            pos += 3;
            if ((ctrl & ~0x2e) != 0)
                throw new InvalidDataException("ZXY: unknown control record.");
            if ((ctrl & 0x08) != 0)
                dx = -dx;
            if ((ctrl & 0x04) != 0)
                dy = -dy;
            if ((ctrl & 0x02) != 0)
            {
                x += dx;
                y += dy;
                stitches.Push(x, y, EmbroideryCommand.Jump);
                continue;
            }
            if ((ctrl & 0x20) != 0)
            {
                if (data[pos - 2] == 0xff)
                {
                    ended = true;
                    break;
                }
                stitches.Push(x, y, EmbroideryCommand.ColorChange);
                continue;
            }
            x += dx;
            y += dy;
            stitches.Push(x, y, EmbroideryCommand.Stitch);
        }
        if (!ended)
            throw new InvalidDataException("ZXY: end record is missing.");
        stitches.Push(x, y, EmbroideryCommand.End);
        return new EmbroideryPattern(stitches.ToArray(), stitches.Count);
    }

    // Bit 0x04 flips the default negative Y; bit 0x08 negates X.

    // Three-byte header stores the stitch start distance in big-endian U16.
    public static byte[] Write(EmbroideryPattern pattern, string? variant = null)
    {
        var buf = new EmbroideryByteWriter(4096);
        buf.WriteBytes([0x00, 0x00, 0x00]);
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
                        WriteRecord(buf, px, py, 0x02);
                        dx -= px;
                        dy -= py;
                    }
                    if (command != EmbroideryCommand.Jump || dx != 0 || dy != 0)
                        WriteRecord(buf, dx, dy, command == EmbroideryCommand.Stitch ? 0x00 : 0x02);
                    break;
                case EmbroideryCommand.Trim:
                case EmbroideryCommand.SequinMode:
                    break;
                case EmbroideryCommand.ColorChange:
                case EmbroideryCommand.Stop:
                    buf.WriteBytes([0x20, 0x00, 0x00]);
                    break;

                // A 0xFF delta byte with control 0x20 marks end of data.
                case EmbroideryCommand.End:
                    buf.WriteBytes([0x20, 0xff, 0x00]);
                    return buf.ToArray();
            }
        }
        buf.WriteBytes([0x20, 0xff, 0x00]);
        return buf.ToArray();
    }

    private static void WriteRecord(EmbroideryByteWriter buf, int dx, int dy, int cmd)
    {

        // Bit 0x08 negates X; bit 0x04 flips the default negative Y.
        var ctrl = cmd;
        if (dx < 0)
            ctrl |= 0x08;
        if (dy >= 0)
            ctrl |= 0x04;
        buf.WriteU8(ctrl);
        buf.WriteU8(Math.Abs(dx));
        buf.WriteU8(Math.Abs(dy));
    }
}
