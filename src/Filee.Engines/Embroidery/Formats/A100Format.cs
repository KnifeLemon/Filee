// Reads and writes Toyota A100 embroidery files.

using static Filee.Engines.Embroidery.EmbroideryHelpers;

namespace Filee.Engines.Embroidery.Formats;

/// <summary>A100 uses headerless four-byte sign-magnitude delta records.</summary>
internal static class A100Format
{
    private const int MaxDelta = 127;

    public static EmbroideryPattern Read(byte[] data)
    {
        if (data.Length < 8 || data.Length % 4 != 0)
            throw new InvalidDataException("A100: invalid record stream.");
        var stitches = new EmbroideryStitchBuffer(Math.Max(1000, data.Length / 4 + 8));
        int absX = 0, absY = 0;
        var hasStitches = false;
        for (var pos = 0; pos + 3 < data.Length; pos += 4)
        {
            var b0 = data[pos];
            if (data[pos + 1] != 0 || b0 is not (0x00 or 0x01 or 0x61))
                throw new InvalidDataException("A100: unknown control record.");
            var dx = SignMagnitude(data[pos + 2]);
            var dy = SignMagnitude(data[pos + 3]);
            if (b0 == 0x61)
            {
                absX += dx;
                absY -= dy;
                stitches.Push(absX, absY, EmbroideryCommand.Stitch);
                hasStitches = true;
            }
            else if (b0 == 0x01)
            {
                absX += dx;
                absY -= dy;
                stitches.Push(absX, absY, EmbroideryCommand.Jump);
            }
            else
            {
                stitches.Push(absX, absY, EmbroideryCommand.ColorChange);
            }
        }
        if (!hasStitches)
            throw new InvalidDataException("A100: no stitch records found.");
        stitches.Push(absX, absY, EmbroideryCommand.End);
        return new EmbroideryPattern(stitches.ToArray(), stitches.Count);
    }

    // Stitches use 0x61, jumps 0x01 and colour changes four zero bytes.
    public static byte[] Write(EmbroideryPattern pattern, string? variant = null)
    {
        var buf = new EmbroideryByteWriter(4096);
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
                    WriteMove(buf, dx, dy, 0x61);
                    break;
                case EmbroideryCommand.Jump:
                case EmbroideryCommand.SequinEject:
                    xx = x;
                    yy = y;
                    WriteMove(buf, dx, dy, 0x01);
                    break;
                case EmbroideryCommand.Trim:
                case EmbroideryCommand.SequinMode:
                    break;
                case EmbroideryCommand.ColorChange:
                case EmbroideryCommand.Stop:
                    if (dx != 0 || dy != 0)
                    {
                        WriteMove(buf, dx, dy, 0x01);
                        xx = x;
                        yy = y;
                    }
                    buf.WriteBytes([0x00, 0x00, 0x00, 0x00]);
                    break;

                // The stream ends at the End command with no explicit terminator.
                case EmbroideryCommand.End:
                    return buf.ToArray();
            }
        }
        return buf.ToArray();
    }

    private static int SignMagnitude(byte value) => (value & 0x80) != 0 ? -(value & 0x7f) : value;

    private static int EncodeSignMag(int value) => value < 0 ? -value | 0x80 : value;

    private static void WriteMove(EmbroideryByteWriter buf, int dx, int dy, int finalCmd)
    {
        while (Math.Abs(dx) > MaxDelta || Math.Abs(dy) > MaxDelta)
        {
            var px = Math.Clamp(dx, -MaxDelta, MaxDelta);
            var py = Math.Clamp(dy, -MaxDelta, MaxDelta);
            buf.WriteBytes([0x01, 0x00, (byte)EncodeSignMag(px), (byte)EncodeSignMag(-py)]);
            dx -= px;
            dy -= py;
        }

        // Magnitudes fit seven bits; Y is negated on write.
        buf.WriteBytes([(byte)finalCmd, 0x00, (byte)EncodeSignMag(dx), (byte)EncodeSignMag(-dy)]);
    }
}
