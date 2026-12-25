// Reads and writes Barudan and Sunstar DAT embroidery files.

using static Filee.Engines.Embroidery.EmbroideryHelpers;

namespace Filee.Engines.Embroidery.Formats;

/// <summary>DAT reads Barudan records first and falls back to Sunstar's headered layout.</summary>
internal static class DatFormat
{
    private const int MaxDelta = 127;
    private const int SunstarOffset = 0x100;

    public static EmbroideryPattern Read(byte[] data)
    {
        var stitches = new EmbroideryStitchBuffer(Math.Max(1000, (int)Math.Ceiling(data.Length / 3.0 * 1.1)));
        if (!ParseBarudan(data, stitches))
        {
            stitches.Count = 0;
            ParseSunstar(data, stitches);
        }
        return new EmbroideryPattern(stitches.ToArray(), stitches.Count);
    }

    public static byte[] Write(EmbroideryPattern pattern, string? variant = null)
    {
        var buf = new EmbroideryByteWriter(pattern.StitchCount * 3 + 3);
        int xx = 0, yy = 0, needle = 1;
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
                    WriteSplit(buf, dx, dy, 0x00);
                    xx = x;
                    yy = y;
                    break;
                case EmbroideryCommand.Jump:
                    if (dx != 0 || dy != 0)
                        WriteSplit(buf, dx, dy, 0x01);
                    xx = x;
                    yy = y;
                    break;
                case EmbroideryCommand.Trim:
                    buf.WriteBytes([0xe7, 0x00, 0x00]);
                    break;
                case EmbroideryCommand.Stop:
                    if (dx != 0 || dy != 0)
                        WriteSplit(buf, dx, dy, 0x01);
                    buf.WriteBytes([0xe8, 0x00, 0x00]);
                    xx = x;
                    yy = y;
                    break;
                case EmbroideryCommand.ColorChange:
                    if (dx != 0 || dy != 0)
                        WriteSplit(buf, dx, dy, 0x01);
                    needle++;
                    buf.WriteBytes([(byte)(0xe8 + ((needle - 1) % 15 + 1)), 0x00, 0x00]);
                    xx = x;
                    yy = y;
                    break;
                case EmbroideryCommand.SequinEject:
                    WriteSplit(buf, dx, dy, 0x01);
                    xx = x;
                    yy = y;
                    break;
                case EmbroideryCommand.SequinMode:
                    break;

                // 0x98 ends the Barudan DAT stitch stream.
                case EmbroideryCommand.End:
                    buf.WriteBytes([0x98, 0x00, 0x00]);
                    return buf.ToArray();
            }
        }
        buf.WriteBytes([0x98, 0x00, 0x00]);
        return buf.ToArray();
    }

    private static int BuildCtrl(int dx, int dy, int cmd)
    {
        var ctrl = 0x80 | cmd;
        if (dy >= 0)
            ctrl |= 0x40;
        if (dx <= 0)
            ctrl |= 0x20;
        return ctrl;
    }

    private static void WriteRecord(EmbroideryByteWriter buf, int dx, int dy, int cmd)
    {
        buf.WriteU8(BuildCtrl(dx, dy, cmd));
        buf.WriteU8(Math.Abs(dy));
        buf.WriteU8(Math.Abs(dx));
    }

    private static void WriteSplit(EmbroideryByteWriter buf, int dx, int dy, int finalCmd)
    {
        while (Math.Abs(dx) > MaxDelta || Math.Abs(dy) > MaxDelta)
        {
            var px = Math.Clamp(dx, -MaxDelta, MaxDelta);
            var py = Math.Clamp(dy, -MaxDelta, MaxDelta);
            WriteRecord(buf, px, py, 0x01);
            dx -= px;
            dy -= py;
        }
        WriteRecord(buf, dx, dy, finalCmd);
    }

    // Bit 7 must be set on every Barudan control byte.
    private static bool ParseBarudan(byte[] data, EmbroideryStitchBuffer stitches)
    {
        if (data.Length < 3 || (data[0] & 0x80) == 0)
            return false;
        var pos = 0;
        int x = 0, y = 0;
        while (pos + 2 < data.Length)
        {
            var ctrl = data[pos];
            var dy = -data[pos + 1];
            int dx = data[pos + 2];
            pos += 3;
            if ((ctrl & 0x80) == 0)
                break;
            if ((ctrl & 0x20) != 0)
                dx = -dx;
            if ((ctrl & 0x40) != 0)
                dy = -dy;
            var cmd = ctrl & 0x1f;
            if (cmd is 0x00 or 0x02 or 0x04)
            {
                if (cmd == 0x00 || dx != 0 || dy != 0)
                {
                    x += dx;
                    y += dy;
                    stitches.Push(x, y, EmbroideryCommand.Stitch);
                }
                continue;
            }
            if (cmd is 0x01 or 0x03 or 0x05)
            {
                if (cmd == 0x01 || dx != 0 || dy != 0)
                {
                    x += dx;
                    y += dy;
                    stitches.Push(x, y, EmbroideryCommand.Jump);
                }
                continue;
            }
            if (cmd is 0x06 or 0x07)
            {
                stitches.Push(x, y, EmbroideryCommand.Trim);
                if (dx != 0 || dy != 0)
                {
                    x += dx;
                    y += dy;
                    stitches.Push(x, y, EmbroideryCommand.Jump);
                }
                continue;
            }
            if (cmd == 0x08)
            {
                stitches.Push(x, y, EmbroideryCommand.Stop);
                if (dx != 0 || dy != 0)
                {
                    x += dx;
                    y += dy;
                    stitches.Push(x, y, EmbroideryCommand.Jump);
                }
                continue;
            }
            if (cmd is >= 0x09 and <= 0x17)
            {
                stitches.Push(x, y, EmbroideryCommand.ColorChange);
                if (dx != 0 || dy != 0)
                {
                    x += dx;
                    y += dy;
                    stitches.Push(x, y, EmbroideryCommand.Jump);
                }
                continue;
            }
            break;
        }
        stitches.Push(x, y, EmbroideryCommand.End);
        return true;
    }

    // Sunstar DAT stores records starting at 0x100 after a zero header.
    private static void ParseSunstar(byte[] data, EmbroideryStitchBuffer stitches)
    {
        if (data.Length <= SunstarOffset + 2)
            return;
        var pos = SunstarOffset;
        int x = 0, y = 0;
        while (pos + 2 < data.Length)
        {
            var xRaw = data[pos];
            var yRaw = data[pos + 1];
            var ctrl = data[pos + 2];
            pos += 3;
            var dx = xRaw & 0x7f;
            var dy = yRaw & 0x7f;
            if ((xRaw & 0x80) != 0)
                dx = -dx;
            if ((yRaw & 0x80) != 0)
                dy = -dy;
            dy = -dy;
            if (ctrl is 0x07 or 0x84)
            {
                x += dx;
                y += dy;
                stitches.Push(x, y, EmbroideryCommand.Stitch);
                continue;
            }
            if (ctrl == 0x04)
            {
                x += dx;
                y += dy;
                stitches.Push(x, y, EmbroideryCommand.Jump);
                continue;
            }
            if (ctrl == 0x80)
            {
                stitches.Push(x, y, EmbroideryCommand.Trim);
                if (dx != 0 || dy != 0)
                {
                    x += dx;
                    y += dy;
                    stitches.Push(x, y, EmbroideryCommand.Jump);
                }
                continue;
            }

            // Control 0x87 carries a colour change and optional repositioning.
            if (ctrl == 0x87)
            {
                stitches.Push(x, y, EmbroideryCommand.ColorChange);
                if (dx != 0 || dy != 0)
                {
                    x += dx;
                    y += dy;
                    stitches.Push(x, y, EmbroideryCommand.Jump);
                }
                continue;
            }
            break;
        }

        // Sunstar stream ends at control 0x00 or EOF.
        stitches.Push(x, y, EmbroideryCommand.End);
    }
}
