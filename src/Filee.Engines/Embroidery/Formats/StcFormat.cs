// Reads and writes Sunstar STC embroidery files.

using static Filee.Engines.Embroidery.EmbroideryHelpers;

namespace Filee.Engines.Embroidery.Formats;

/// <summary>STC stores three-byte signed records after a 0x28 header.</summary>
internal static class StcFormat
{
    private const int Skip = 0x28;
    private const int MaxDelta = 127;
    private const int EndMarker = 25;

    public static EmbroideryPattern Read(byte[] data)
    {
        if (data.Length < Skip + 3)
            throw new InvalidDataException("STC file too short.");
        var stitches = new EmbroideryStitchBuffer(Math.Max(1000, (int)Math.Ceiling((data.Length - Skip) / 3.0 * 1.1)));
        var pos = Skip;
        int x = 0, y = 0;
        var ended = false;
        while (pos + 2 < data.Length)
        {
            var xRaw = data[pos];
            var yRaw = data[pos + 1];
            var ctrl = data[pos + 2];
            pos += 3;
            if (ctrl > EndMarker)
                throw new InvalidDataException("STC: unknown control record.");
            if (ctrl == EndMarker)
            {
                if (xRaw != 0 || yRaw != 0)
                    throw new InvalidDataException("STC: invalid end record.");
                ended = true;
                break;
            }
            var dx = (sbyte)xRaw;
            var dy = -(sbyte)yRaw;
            x += dx;
            y += dy;
            stitches.Push(x, y, ctrl switch
            {
                0x01 => EmbroideryCommand.Stitch,
                0x00 => EmbroideryCommand.Jump,
                _ => EmbroideryCommand.ColorChange,
            });
        }
        if (!ended)
            throw new InvalidDataException("STC: end record is missing.");
        stitches.Push(x, y, EmbroideryCommand.End);
        return new EmbroideryPattern(stitches.ToArray(), stitches.Count);
    }

    // Control 0x01 stitches, 0x00 jumps, 25 ends and higher values select needles.
    public static byte[] Write(EmbroideryPattern pattern, string? variant = null)
    {
        var buf = new EmbroideryByteWriter(4096);
        buf.WritePadding(Skip);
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
                case EmbroideryCommand.Jump:
                case EmbroideryCommand.SequinEject:
                    xx = x;
                    yy = y;
                    while (Math.Abs(dx) > MaxDelta || Math.Abs(dy) > MaxDelta)
                    {
                        var px = Math.Clamp(dx, -MaxDelta, MaxDelta);
                        var py = Math.Clamp(dy, -MaxDelta, MaxDelta);
                        buf.WriteS8(px);
                        buf.WriteS8(-py);
                        buf.WriteU8(0x00);
                        dx -= px;
                        dy -= py;
                    }

                    // A final control byte of 1 stitches, 0 jumps and higher values change colour.
                    if (command != EmbroideryCommand.Jump || dx != 0 || dy != 0)
                    {
                        buf.WriteS8(dx);
                        buf.WriteS8(-dy);
                        buf.WriteU8(command == EmbroideryCommand.Stitch ? 0x01 : 0x00);
                    }
                    break;
                case EmbroideryCommand.Trim:
                case EmbroideryCommand.SequinMode:
                    break;
                case EmbroideryCommand.ColorChange:
                case EmbroideryCommand.Stop:
                    needle++;
                    buf.WriteBytes([0x00, 0x00, (byte)(needle + 2)]);
                    break;
                case EmbroideryCommand.End:
                    buf.WriteBytes([0x00, 0x00, EndMarker]);
                    return buf.ToArray();
            }
        }
        buf.WriteBytes([0x00, 0x00, EndMarker]);
        return buf.ToArray();
    }
}
