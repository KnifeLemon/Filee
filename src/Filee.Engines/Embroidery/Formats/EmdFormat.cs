// Reads and writes Elna EMD embroidery files.

using static Filee.Engines.Embroidery.EmbroideryHelpers;

namespace Filee.Engines.Embroidery.Formats;

/// <summary>EMD uses signed two-byte records and 0x80-prefixed control codes.</summary>
internal static class EmdFormat
{
    private const int HeaderSize = 0x30;
    private const int MaxDelta = 127;

    public static EmbroideryPattern Read(byte[] data)
    {
        var hasControl = false;
        for (var i = HeaderSize; i + 1 < data.Length; i++)
            if (data[i] == 0x80 && data[i + 1] is 0x80 or 0x2a or 0x7d or 0xad or 0x90 or 0xfd)
            {
                hasControl = true;
                break;
            }
        if (!hasControl)
            throw new InvalidDataException("EMD: no control records found.");
        var stitches = new EmbroideryStitchBuffer(Math.Max(1000, (int)Math.Ceiling((data.Length - HeaderSize) / 2.0 * 1.1)));
        var pos = HeaderSize;
        int x = 0, y = 0;
        var ended = false;
        while (pos + 1 < data.Length)
        {
            var b0 = data[pos];
            var b1 = data[pos + 1];
            pos += 2;
            if (b0 != 0x80)
            {
                x += (sbyte)b0;
                y -= (sbyte)b1;
                stitches.Push(x, y, EmbroideryCommand.Stitch);
                continue;
            }
            if (b1 == 0xfd)
            {
                ended = true;
                break;
            }
            if (b1 == 0x80)
            {
                if (pos + 1 >= data.Length)
                    throw new InvalidDataException("EMD: truncated jump record.");
                x += (sbyte)data[pos];
                y -= (sbyte)data[pos + 1];
                pos += 2;
                stitches.Push(x, y, EmbroideryCommand.Jump);
                continue;
            }
            if (b1 == 0x2a)
            {
                stitches.Push(x, y, EmbroideryCommand.ColorChange);
                continue;
            }
            if (b1 == 0x7d)
                continue;
            if (b1 is 0xad or 0x90)
            {
                stitches.Push(x, y, EmbroideryCommand.Trim);
                continue;
            }
            throw new InvalidDataException("EMD: unknown control record.");
        }
        if (!ended)
            throw new InvalidDataException("EMD: end record is missing.");
        stitches.Push(x, y, EmbroideryCommand.End);
        return new EmbroideryPattern(stitches.ToArray(), stitches.Count);
    }

    // Control 0x80 prefixes jumps and colour, trim and end codes.
    public static byte[] Write(EmbroideryPattern pattern, string? variant = null)
    {
        var buf = new EmbroideryByteWriter(4096);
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
                    xx = x;
                    yy = y;
                    while (Math.Abs(dx) > MaxDelta || Math.Abs(dy) > MaxDelta)
                    {
                        var px = Math.Clamp(dx, -MaxDelta, MaxDelta);
                        var py = Math.Clamp(dy, -MaxDelta, MaxDelta);
                        buf.WriteBytes([0x80, 0x80]);
                        buf.WriteS8(px);
                        buf.WriteS8(-py);
                        dx -= px;
                        dy -= py;
                    }
                    buf.WriteS8(dx);
                    buf.WriteS8(-dy);
                    break;
                case EmbroideryCommand.Jump:
                case EmbroideryCommand.SequinEject:
                    xx = x;
                    yy = y;
                    while (Math.Abs(dx) > MaxDelta || Math.Abs(dy) > MaxDelta)
                    {
                        var px = Math.Clamp(dx, -MaxDelta, MaxDelta);
                        var py = Math.Clamp(dy, -MaxDelta, MaxDelta);
                        buf.WriteBytes([0x80, 0x80]);
                        buf.WriteS8(px);
                        buf.WriteS8(-py);
                        dx -= px;
                        dy -= py;
                    }
                    buf.WriteBytes([0x80, 0x80]);
                    buf.WriteS8(dx);
                    buf.WriteS8(-dy);
                    break;
                case EmbroideryCommand.Trim:
                    buf.WriteBytes([0x80, 0xad]);
                    break;
                case EmbroideryCommand.ColorChange:
                case EmbroideryCommand.Stop:
                    buf.WriteBytes([0x80, 0x2a]);
                    break;
                case EmbroideryCommand.SequinMode:
                    break;

                // 0x80 0xFD closes the design.
                case EmbroideryCommand.End:
                    buf.WriteBytes([0x80, 0xfd]);
                    return buf.ToArray();
            }
        }
        buf.WriteBytes([0x80, 0xfd]);
        return buf.ToArray();
    }
}
