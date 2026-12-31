// Reads and writes Brother BRO embroidery files.

using static Filee.Engines.Embroidery.EmbroideryHelpers;

namespace Filee.Engines.Embroidery.Formats;

/// <summary>BRO stores two-byte stitches after a 256-byte header with 0x80 control records.</summary>
internal static class BroFormat
{
    private const int HeaderSize = 0x100;
    private const int MaxSmallDelta = 127;

    public static EmbroideryPattern Read(byte[] data)
    {
        if (data.Length < HeaderSize + 3)
            throw new InvalidDataException("BRO file too short.");
        var stitches = new EmbroideryStitchBuffer(Math.Max(1000, (int)Math.Ceiling((data.Length - HeaderSize) / 2.0 * 1.1)));
        var pos = HeaderSize;
        int x = 0, y = 0;
        var ended = false;
        while (pos + 1 < data.Length)
        {
            var b0 = data[pos++];
            if (b0 != 0x80)
            {
                x += (sbyte)b0;
                y -= (sbyte)data[pos];
                pos++;
                stitches.Push(x, y, EmbroideryCommand.Stitch);
                continue;
            }
            if (pos + 1 >= data.Length || data[pos] != 0x00)
                throw new InvalidDataException("BRO: invalid control prefix.");
            pos++;
            var ctrl = data[pos++];
            if (ctrl == 0x00)
                continue;
            if (ctrl is 0x02 or 0xe0)
            {
                ended = true;
                break;
            }
            if (ctrl is 0x7e or 0x03 or (> 0xe0 and < 0xf0))
            {
                if (pos + 3 >= data.Length)
                    throw new InvalidDataException("BRO: truncated control record.");
                var dx = ReadS16LE(data, pos);
                pos += 2;
                var dy = ReadS16LE(data, pos);
                pos += 2;
                if (ctrl > 0xe0)
                {
                    stitches.Push(x, y, EmbroideryCommand.ColorChange);
                    x += dx;
                    y -= dy;
                    stitches.Push(x, y, EmbroideryCommand.Jump);
                }
                else
                {
                    x += dx;
                    y -= dy;
                    stitches.Push(x, y, EmbroideryCommand.Jump);
                }
                continue;
            }
            throw new InvalidDataException("BRO: unknown control record.");
        }
        if (!ended)
            throw new InvalidDataException("BRO: end record is missing.");
        stitches.Push(x, y, EmbroideryCommand.End);
        return new EmbroideryPattern(stitches.ToArray(), stitches.Count);
    }

    // Stitches are signed bytes; controls use a 0x80 lead with 16-bit jump deltas.
    public static byte[] Write(EmbroideryPattern pattern, string? variant = null)
    {
        var buf = new EmbroideryByteWriter(8192);
        buf.WritePadding(HeaderSize);
        int xx = 0, yy = 0, needle = 0;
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
                    xx = x;
                    yy = y;
                    while (Math.Abs(dx) > MaxSmallDelta || Math.Abs(dy) > MaxSmallDelta)
                    {
                        var px = Math.Clamp(dx, -MaxSmallDelta, MaxSmallDelta);
                        var py = Math.Clamp(dy, -MaxSmallDelta, MaxSmallDelta);
                        WriteJump(buf, px, py);
                        dx -= px;
                        dy -= py;
                    }
                    buf.WriteS8(dx);
                    buf.WriteS8(-dy);
                    break;
                case EmbroideryCommand.Jump:
                    xx = x;
                    yy = y;
                    if (dx != 0 || dy != 0)
                        WriteJump(buf, dx, dy);
                    break;
                case EmbroideryCommand.Trim:
                case EmbroideryCommand.SequinMode:
                    break;
                case EmbroideryCommand.ColorChange:
                    needle++;
                    buf.WriteBytes([0x80, 0x00, (byte)(0xe0 + ((needle - 1) % 15 + 1))]);
                    if (dx != 0 || dy != 0)
                    {
                        xx = x;
                        yy = y;
                    }
                    buf.WriteU16LE(dx & 0xffff);
                    buf.WriteU16LE(-dy & 0xffff);
                    break;
                case EmbroideryCommand.Stop:
                    if (dx != 0 || dy != 0)
                    {
                        xx = x;
                        yy = y;
                        WriteJump(buf, dx, dy);
                    }
                    needle++;
                    buf.WriteBytes([0x80, 0x00, (byte)(0xe0 + ((needle - 1) % 15 + 1)), 0x00, 0x00, 0x00, 0x00]);
                    break;
                case EmbroideryCommand.SequinEject:
                    xx = x;
                    yy = y;
                    WriteJump(buf, dx, dy);
                    break;

                // 0x80 0x00 0x02 ends the BRO stream.
                case EmbroideryCommand.End:
                    buf.WriteBytes([0x80, 0x00, 0x02]);
                    return buf.ToArray();
            }
        }
        buf.WriteBytes([0x80, 0x00, 0x02]);
        return buf.ToArray();
    }

    private static void WriteJump(EmbroideryByteWriter buf, int dx, int dy)
    {
        buf.WriteBytes([0x80, 0x00, 0x7e]);
        buf.WriteU16LE(dx & 0xffff);
        buf.WriteU16LE(-dy & 0xffff);
    }
}
