// Reads and writes Barudan DSB embroidery files.

using static Filee.Engines.Embroidery.EmbroideryHelpers;

namespace Filee.Engines.Embroidery.Formats;

/// <summary>DSB uses a DST header with three-byte Barudan stitch records.</summary>
internal static class DsbFormat
{
    private const int HeaderSize = 512;
    private const int MaxDelta = 127;

    public static EmbroideryPattern Read(byte[] data)
    {
        if (data.Length < HeaderSize + 3 || System.Text.Encoding.Latin1.GetString(data, 0, 3) != "LA:")
            throw new InvalidDataException("DSB: invalid header.");
        var metadata = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        var threads = new List<EmbroideryThread>();
        var stitches = new EmbroideryStitchBuffer(Math.Max(1000, (int)Math.Ceiling((data.Length - HeaderSize) / 3.0 * 1.1)));
        ParseDstHeader(data, metadata, threads);
        ParseStitches(data, stitches);
        return new EmbroideryPattern(stitches.ToArray(), stitches.Count, threads, metadata);
    }

    public static byte[] Write(EmbroideryPattern pattern, string? variant = null)
    {
        var buf = new EmbroideryByteWriter(65536);
        EmbroideryWriterHelpers.WriteDstHeader(buf, pattern);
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
                    {
                        WriteSplit(buf, dx, dy, 0x01);
                        xx = x;
                        yy = y;
                    }
                    buf.WriteBytes([0xe8, 0x00, 0x00]);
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
                case EmbroideryCommand.End:
                    buf.WriteBytes([0xf8, 0x00, 0x00]);
                    EmbroideryWriterHelpers.PatchDstStitchCount(buf, (buf.Position - HeaderSize) / 3);
                    return buf.ToArray();
            }
        }
        buf.WriteBytes([0xf8, 0x00, 0x00]);
        EmbroideryWriterHelpers.PatchDstStitchCount(buf, (buf.Position - HeaderSize) / 3);
        return buf.ToArray();
    }

    // Bit 0x40 makes Y positive; bit 0x20 makes X negative.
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

    // Control 0xF8 terminates DSB records.
    private static void ParseStitches(byte[] data, EmbroideryStitchBuffer stitches)
    {
        var pos = HeaderSize;
        int x = 0, y = 0;
        var ended = false;
        while (pos + 2 < data.Length)
        {
            var ctrl = data[pos];
            var dy = -data[pos + 1];
            int dx = data[pos + 2];
            pos += 3;
            if ((ctrl & 0x80) == 0)
                throw new InvalidDataException("DSB: missing control bit.");
            if (ctrl == 0xf8)
            {
                if (dx != 0 || dy != 0)
                    throw new InvalidDataException("DSB: invalid end record.");
                ended = true;
                break;
            }
            if ((ctrl & 0x40) != 0)
                dy = -dy;
            if ((ctrl & 0x20) != 0)
                dx = -dx;
            var cmd = ctrl & 0x1f;
            if (cmd == 0)
            {
                x += dx;
                y += dy;
                stitches.Push(x, y, EmbroideryCommand.Stitch);
                continue;
            }
            if (cmd == 1)
            {
                x += dx;
                y += dy;
                stitches.Push(x, y, EmbroideryCommand.Jump);
                continue;
            }
            if (ctrl == 0xe7)
            {
                stitches.Push(x, y, EmbroideryCommand.Trim);
                continue;
            }
            if (ctrl == 0xe8)
            {
                stitches.Push(x, y, EmbroideryCommand.Stop);
                continue;
            }
            if (ctrl is >= 0xe9 and < 0xf8)
            {
                stitches.Push(x, y, EmbroideryCommand.ColorChange);
                continue;
            }
            throw new InvalidDataException("DSB: unknown control record.");
        }
        if (!ended)
            throw new InvalidDataException("DSB: end record is missing.");
        stitches.Push(x, y, EmbroideryCommand.End);
    }
}
