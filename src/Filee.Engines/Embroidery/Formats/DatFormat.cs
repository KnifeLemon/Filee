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
        if (data.Length < 12 || data.Length % 3 != 0)
            throw new InvalidDataException("DAT: invalid record stream.");
        var stitches = new EmbroideryStitchBuffer(Math.Max(1000, data.Length / 3 + 8));
        if ((data[0] & 0x80) != 0)
            ParseBarudan(data, stitches);
        else
            ParseSunstar(data, stitches);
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
    private static void ParseBarudan(byte[] data, EmbroideryStitchBuffer stitches)
    {
        var pos = 0;
        int x = 0, y = 0;
        var ended = false;
        while (pos + 2 < data.Length)
        {
            var ctrl = data[pos];
            var dy = -data[pos + 1];
            int dx = data[pos + 2];
            pos += 3;
            if ((ctrl & 0x80) == 0)
                throw new InvalidDataException("DAT: missing control bit.");
            if ((ctrl & 0x1f) == 0x18)
            {
                if (dx != 0 || dy != 0)
                    throw new InvalidDataException("DAT: invalid end record.");
                for (var tail = pos; tail < data.Length; tail++)
                    if (data[tail] != 0)
                        throw new InvalidDataException("DAT: trailing data after end record.");
                ended = true;
                break;
            }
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
            throw new InvalidDataException("DAT: unknown control record.");
        }
        if (!ended)
            throw new InvalidDataException("DAT: end record is missing.");
        stitches.Push(x, y, EmbroideryCommand.End);
    }

    // Sunstar DAT stores records starting at 0x100 after a zero header.
    private static void ParseSunstar(byte[] data, EmbroideryStitchBuffer stitches)
    {
        RequireZeroHeader(data, SunstarOffset);
        var pos = SunstarOffset;
        int x = 0, y = 0;
        var ended = false;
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
            if (ctrl == 0x00 && dx == 0 && dy == 0)
            {
                ended = true;
                break;
            }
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
            throw new InvalidDataException("DAT: unknown Sunstar control record.");
        }
        if (!ended)
            throw new InvalidDataException("DAT: end record is missing.");
        stitches.Push(x, y, EmbroideryCommand.End);
    }
}
