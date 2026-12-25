// Reads and writes Barudan U01 embroidery files.

using static Filee.Engines.Embroidery.EmbroideryHelpers;

namespace Filee.Engines.Embroidery.Formats;

/// <summary>U01 packs sign and command bits into a three-byte record after a 256-byte header.</summary>
internal static class U01Format
{
    private const int HeaderSize = 0x100;
    private const int MaxDelta = 127;

    public static EmbroideryPattern Read(byte[] data)
    {
        if (data.Length < HeaderSize + 3 || (data.Length - HeaderSize) % 3 != 0)
            throw new InvalidDataException("U01: invalid record stream.");
        var stitches = new EmbroideryStitchBuffer(Math.Max(1000, (data.Length - HeaderSize) / 3 + 8));
        var pos = HeaderSize;
        int x = 0, y = 0;
        var ended = false;
        while (pos + 2 < data.Length)
        {
            var ctrl = data[pos];
            int dy = -data[pos + 1];
            int dx = data[pos + 2];
            pos += 3;
            if ((ctrl & 0x80) == 0)
                throw new InvalidDataException("U01: missing control bit.");
            if ((ctrl & 0x20) != 0)
                dx = -dx;
            if ((ctrl & 0x40) != 0)
                dy = -dy;
            var cmd = ctrl & 0x1f;
            if (cmd == 0x18)
            {
                if (dx != 0 || dy != 0)
                    throw new InvalidDataException("U01: invalid end record.");
                ended = true;
                break;
            }
            if (cmd is 0x02 or 0x04)
            {
                if (dx != 0 || dy != 0)
                {
                    x += dx;
                    y += dy;
                    stitches.Push(x, y, EmbroideryCommand.Stitch);
                }
                continue;
            }
            if (cmd is 0x01 or 0x03 or 0x05)
            {
                if (dx != 0 || dy != 0)
                {
                    x += dx;
                    y += dy;
                    stitches.Push(x, y, EmbroideryCommand.Jump);
                }
                continue;
            }
            if (cmd == 0x00)
            {
                x += dx;
                y += dy;
                stitches.Push(x, y, EmbroideryCommand.Stitch);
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

            // Needle codes 0x09-0x17 select thread colours; 0x18 ends the stream.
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
            throw new InvalidDataException("U01: unknown control record.");
        }
        if (!ended)
            throw new InvalidDataException("U01: end record is missing.");
        stitches.Push(x, y, EmbroideryCommand.End);
        return new EmbroideryPattern(stitches.ToArray(), stitches.Count);
    }

    public static byte[] Write(EmbroideryPattern pattern, string? variant = null)
    {
        var buf = new EmbroideryByteWriter(65536);
        buf.WritePadding(0x80, 0x30);
        if (pattern.StitchCount == 0)
        {
            buf.WritePadding(HeaderSize - buf.Position);
            buf.WriteBytes([0xf8, 0x00, 0x00]);
            return buf.ToArray();
        }
        var lastIdx = pattern.StitchCount - 1;
        var lastX = RoundInt(pattern.Stitches[lastIdx * StitchStride]);
        var lastY = RoundInt(pattern.Stitches[lastIdx * StitchStride + 1]);
        var minX = RoundInt(pattern.Bounds.MinX);
        var minY = RoundInt(pattern.Bounds.MinY);
        var maxX = RoundInt(pattern.Bounds.MaxX);
        var maxY = RoundInt(pattern.Bounds.MaxY);
        buf.WriteU16LE(minX);
        buf.WriteU16LE(-maxY);
        buf.WriteU16LE(maxX);
        buf.WriteU16LE(-minY);
        buf.WriteU32LE(0);
        buf.WriteU32LE(pattern.StitchCount + 1);
        buf.WriteU16LE(lastX);
        buf.WriteU16LE(-lastY);
        buf.WritePadding(HeaderSize - buf.Position);

        int xx = 0, yy = 0, needle = 1;

        // Needle numbers wrap from 14 back to 1 on colour changes.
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
                    WriteRecord(buf, 0, 0, 0x07);
                    break;
                case EmbroideryCommand.Stop:
                    WriteSplit(buf, dx, dy, 0x08);
                    xx = x;
                    yy = y;
                    break;
                case EmbroideryCommand.ColorChange:
                    needle++;
                    var needleNum = needle >= 15 ? (needle - 1) % 14 + 1 : needle;
                    WriteSplit(buf, dx, dy, 0x08 + needleNum);
                    xx = x;
                    yy = y;
                    break;
                case EmbroideryCommand.End:
                    i = pattern.StitchCount;
                    break;
                case EmbroideryCommand.SequinEject:
                    WriteSplit(buf, dx, dy, 0x01);
                    xx = x;
                    yy = y;
                    break;
                case EmbroideryCommand.SequinMode:
                    break;
            }
        }
        buf.WriteBytes([0xf8, 0x00, 0x00]);
        return buf.ToArray();
    }

    // Bit 0x40 marks positive Y and bit 0x20 marks negative X.
    private static int BuildCmd(int dx, int dy, int flag)
    {
        var cmd = 0x80 | flag;
        if (dy >= 0)
            cmd |= 0x40;
        if (dx <= 0)
            cmd |= 0x20;
        return cmd;
    }

    private static void WriteRecord(EmbroideryByteWriter buf, int dx, int dy, int flag)
    {
        buf.WriteU8(BuildCmd(dx, dy, flag));
        buf.WriteU8(Math.Abs(dy));
        buf.WriteU8(Math.Abs(dx));
    }

    private static void WriteSplit(EmbroideryByteWriter buf, int dx, int dy, int finalFlag) =>
        EmbroideryWriterHelpers.ForEachSplitDelta(dx, dy, MaxDelta, finalFlag == 0x01, (sx, sy, jump) =>
            WriteRecord(buf, RoundInt(sx), RoundInt(sy), jump ? 0x01 : finalFlag));
}
