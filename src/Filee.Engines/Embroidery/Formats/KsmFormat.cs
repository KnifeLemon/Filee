// Reads and writes Pfaff KSM embroidery files.

using static Filee.Engines.Embroidery.EmbroideryHelpers;

namespace Filee.Engines.Embroidery.Formats;

/// <summary>KSM packs three-byte records after a 512-byte DST-style header.</summary>
internal static class KsmFormat
{
    private const int StitchOffset = 0x200;
    private const int MaxDelta = 255;

    public static EmbroideryPattern Read(byte[] data)
    {
        if (data.Length < StitchOffset + 3 || System.Text.Encoding.Latin1.GetString(data, 0, 3) != "LA:" ||
            !System.Text.Encoding.Latin1.GetString(data, 0, StitchOffset).Contains("ST:", StringComparison.Ordinal))
            throw new InvalidDataException("KSM: invalid header.");
        var stitches = new EmbroideryStitchBuffer(Math.Max(1000, (int)Math.Ceiling((data.Length - StitchOffset) / 3.0 * 1.1)));
        var pos = StitchOffset;
        var trimmed = false;
        var justUntrimmed = true;
        var stitchedYet = false;
        var ended = false;
        int x = 0, y = 0;
        while (pos + 2 < data.Length)
        {
            var dy = -data[pos];
            int dx = data[pos + 1];
            var ctrl = data[pos + 2];
            pos += 3;
            if ((ctrl & 0x80) != 0)
                throw new InvalidDataException("KSM: unknown control record.");
            if ((ctrl & 0x40) != 0)
                dx = -dx;
            if ((ctrl & 0x20) != 0)
                dy = -dy;
            ctrl &= 0x1f;
            if (ctrl == 0x08)
            {
                ended = true;
                break;
            }

            // Zero-length moves are dropped except the first stitch right after an untrim, which anchors a colour-change corner.
            if (dx != 0 || dy != 0)
            {
                x += dx;
                y += dy;
                if (trimmed)
                {
                    stitches.Push(x, y, EmbroideryCommand.Jump);
                }
                else
                {
                    stitches.Push(x, y, EmbroideryCommand.Stitch);
                    stitchedYet = true;
                }
                justUntrimmed = false;
            }
            else if (ctrl == 0x00 && justUntrimmed)
            {
                stitches.Push(x, y, EmbroideryCommand.Stitch);
                stitchedYet = true;
                justUntrimmed = false;
            }

            if (ctrl == 0x00)
                continue;
            if (ctrl is 0x07 or 0x13 or 0x1d)
            {
                if (stitchedYet)
                    stitches.Push(x, y, EmbroideryCommand.Trim);
                trimmed = true;
                justUntrimmed = false;
                continue;
            }
            if (ctrl is >= 0x17 and <= 0x19 or 0x1b)
            {
                trimmed = false;
                justUntrimmed = true;
                continue;
            }
            if (ctrl is >= 0x0b and <= 0x12)
            {
                if (stitchedYet)
                    stitches.Push(x, y, EmbroideryCommand.ColorChange);
                trimmed = true;
                justUntrimmed = false;
                continue;
            }
            if (ctrl == 0x05)
            {
                stitches.Push(x, y, EmbroideryCommand.Stop);
                justUntrimmed = false;
                continue;
            }
            throw new InvalidDataException("KSM: unknown control record.");
        }
        if (!ended)
            throw new InvalidDataException("KSM: end record is missing.");
        stitches.Push(x, y, EmbroideryCommand.End);
        return new EmbroideryPattern(stitches.ToArray(), stitches.Count);
    }

    // KSM writes a DST header then 3-byte records starting at 0x200.
    public static byte[] Write(EmbroideryPattern pattern, string? variant = null)
    {
        var buf = new EmbroideryByteWriter(8192);
        EmbroideryWriterHelpers.WriteDstHeader(buf, pattern);
        int xx = 0, yy = 0;
        var trimmed = false;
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
                    if (trimmed)
                    {
                        buf.WriteBytes([0x00, 0x00, 0x17]);
                        trimmed = false;
                    }
                    xx = x;
                    yy = y;
                    WriteMove(buf, dx, dy);
                    break;
                case EmbroideryCommand.Jump:
                    xx = x;
                    yy = y;
                    if (dx == 0 && dy == 0)
                        break;
                    if (!trimmed)
                    {
                        buf.WriteBytes([0x00, 0x00, 0x07]);
                        trimmed = true;
                    }
                    WriteMove(buf, dx, dy);
                    break;

                // Trim emits 0x07 and marks following moves as jumps.
                case EmbroideryCommand.Trim:
                    if (!trimmed)
                    {
                        buf.WriteBytes([0x00, 0x00, 0x07]);
                        trimmed = true;
                    }
                    break;
                case EmbroideryCommand.ColorChange:
                    if (dx != 0 || dy != 0)
                    {
                        if (!trimmed)
                        {
                            buf.WriteBytes([0x00, 0x00, 0x07]);
                            trimmed = true;
                        }
                        WriteMove(buf, dx, dy);
                        xx = x;
                        yy = y;
                    }
                    buf.WriteBytes([0x00, 0x00, 0x0b]);
                    trimmed = true;
                    break;
                case EmbroideryCommand.Stop:
                    if (dx != 0 || dy != 0)
                    {
                        if (!trimmed)
                        {
                            buf.WriteBytes([0x00, 0x00, 0x07]);
                            trimmed = true;
                        }
                        WriteMove(buf, dx, dy);
                        xx = x;
                        yy = y;
                    }
                    buf.WriteBytes([0x00, 0x00, 0x05]);
                    break;
                case EmbroideryCommand.SequinEject:
                    if (trimmed)
                    {
                        buf.WriteBytes([0x00, 0x00, 0x17]);
                        trimmed = false;
                    }
                    xx = x;
                    yy = y;
                    WriteMove(buf, dx, dy);
                    break;
                case EmbroideryCommand.SequinMode:
                    break;

                // 0x00 0x00 0x08 terminates the design.
                case EmbroideryCommand.End:
                    buf.WriteBytes([0x00, 0x00, 0x08]);
                    EmbroideryWriterHelpers.PatchDstStitchCount(buf, (buf.Position - StitchOffset) / 3);
                    return buf.ToArray();
            }
        }
        buf.WriteBytes([0x00, 0x00, 0x08]);
        EmbroideryWriterHelpers.PatchDstStitchCount(buf, (buf.Position - StitchOffset) / 3);
        return buf.ToArray();
    }

    // Bit 0x40 negates X; bit 0x20 flips the default negative Y.
    private static int BuildCtrl(int dx, int dy, int cmd)
    {
        var ctrl = cmd;
        if (dx < 0)
            ctrl |= 0x40;
        if (dy >= 0)
            ctrl |= 0x20;
        return ctrl;
    }

    private static void WriteMove(EmbroideryByteWriter buf, int dx, int dy)
    {
        while (Math.Abs(dx) > MaxDelta || Math.Abs(dy) > MaxDelta)
        {
            var px = Math.Clamp(dx, -MaxDelta, MaxDelta);
            var py = Math.Clamp(dy, -MaxDelta, MaxDelta);
            buf.WriteU8(Math.Abs(py));
            buf.WriteU8(Math.Abs(px));
            buf.WriteU8(BuildCtrl(px, py, 0x00));
            dx -= px;
            dy -= py;
        }

        // Magnitudes cap at 255 with sign bits in the control byte.
        buf.WriteU8(Math.Abs(dy));
        buf.WriteU8(Math.Abs(dx));
        buf.WriteU8(BuildCtrl(dx, dy, 0x00));
    }
}
