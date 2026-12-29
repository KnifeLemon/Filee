// Reads and writes Sunstar SWF SST embroidery files.

using static Filee.Engines.Embroidery.EmbroideryHelpers;

namespace Filee.Engines.Embroidery.Formats;

/// <summary>SST stores three-byte relative records after a 0xA0 zero header.</summary>
internal static class SstFormat
{
    private const int HeaderSize = 0xa0;
    private const int MaxDelta = 255;

    public static EmbroideryPattern Read(byte[] data)
    {
        RequireZeroHeader(data, HeaderSize);
        if (data.Length < HeaderSize + 3)
            throw new InvalidDataException("SST file too short.");
        var stitches = new EmbroideryStitchBuffer(Math.Max(1024, (data.Length - HeaderSize) / 3 + 8));
        var pos = HeaderSize;
        int x = 0, y = 0;
        var ended = false;
        while (pos + 2 < data.Length)
        {
            var rawX = data[pos++];
            var rawY = data[pos++];
            var ctrl = data[pos++];
            if (ctrl == 0x04)
            {
                ended = true;
                break;
            }
            // Only the two sign bits (0x40 negative X, 0x10 positive Y) and command bits 0x00-0x02 occur.
            if ((ctrl & ~0x53) != 0 || (ctrl & 0x03) == 0x03)
                throw new InvalidDataException("SST: invalid control record.");
            int dx = rawX;
            int dy = rawY;
            if ((ctrl & 0x10) == 0)
                dy = -dy;
            if ((ctrl & 0x40) != 0)
                dx = -dx;
            x += dx;
            y += dy;
            var command = (ctrl & 0x01) != 0 ? EmbroideryCommand.ColorChange
                : (ctrl & 0x02) != 0 ? EmbroideryCommand.Jump : EmbroideryCommand.Stitch;
            stitches.Push(x, y, command);
        }
        if (!ended)
            throw new InvalidDataException("SST: end record is missing.");
        stitches.Push(x, y, EmbroideryCommand.End);
        return new EmbroideryPattern(stitches.ToArray(), stitches.Count);
    }

    // Bit 0x10 marks positive Y and bit 0x40 marks negative X.
    public static byte[] Write(EmbroideryPattern pattern, string? variant = null)
    {
        var output = new EmbroideryByteWriter(1024 + pattern.StitchCount * 3);
        output.WritePadding(HeaderSize);
        int px = 0, py = 0;
        void Push(int dx, int dy, int baseCtrl)
        {
            var ctrl = baseCtrl;
            if (dy < 0)
                dy = -dy;
            else
                ctrl |= 0x10;
            if (dx < 0)
            {
                dx = -dx;
                ctrl |= 0x40;
            }
            output.WriteBytes([(byte)dx, (byte)dy, (byte)ctrl]);
        }
        for (var i = 0; i < pattern.StitchCount; i++)
        {
            var idx = i * StitchStride;
            var x = RoundInt(pattern.Stitches[idx]);
            var y = RoundInt(pattern.Stitches[idx + 1]);
            var command = (EmbroideryCommand)pattern.Stitches[idx + 2];
            if (command == EmbroideryCommand.End)
                break;
            if (command is EmbroideryCommand.Trim or EmbroideryCommand.SequinMode)
                continue;
            var dx = x - px;
            var dy = y - py;
            var baseCtrl = command is EmbroideryCommand.Stitch or EmbroideryCommand.SequinEject ? 0 : 0x02;

            // Long moves split into jump prefix records before the final command.
            while (Math.Abs(dx) > MaxDelta || Math.Abs(dy) > MaxDelta)
            {
                var sx = Math.Clamp(dx, -MaxDelta, MaxDelta);
                var sy = Math.Clamp(dy, -MaxDelta, MaxDelta);
                Push(sx, sy, 0x02);
                px += sx;
                py += sy;
                dx -= sx;
                dy -= sy;
            }
            if (command is EmbroideryCommand.ColorChange or EmbroideryCommand.Stop)
            {
                // The colour change record holds no move: the rest of it goes before, as a jump.
                if (dx != 0 || dy != 0)
                    Push(dx, dy, 0x02);
                px = x;
                py = y;
                Push(0, 0, 0x01);
            }
            else
            {
                Push(dx, dy, baseCtrl);
                px = x;
                py = y;
            }
        }
        output.WriteBytes([0x00, 0x00, 0x04]);
        return output.ToArray();
    }
}
