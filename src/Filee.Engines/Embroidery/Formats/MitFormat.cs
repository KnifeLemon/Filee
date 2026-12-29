// Reads and writes Mitsubishi MIT embroidery files.

using static Filee.Engines.Embroidery.EmbroideryHelpers;

namespace Filee.Engines.Embroidery.Formats;

/// <summary>MIT packs five-bit magnitudes and control bits into two-byte records scaled by two.</summary>
internal static class MitFormat
{
    private const double MitScale = 2.0;

    public static EmbroideryPattern Read(byte[] data)
    {
        if (data.Length < 4 || data.Length % 2 != 0)
            throw new InvalidDataException("MIT: invalid record stream.");
        var stitches = new EmbroideryStitchBuffer(Math.Max(1000, (int)Math.Ceiling(data.Length / 2.0 * 1.1)));
        var previousCtrl = -1;
        double absX = 0, absY = 0;
        for (var pos = 0; pos + 1 < data.Length; pos += 2)
        {
            var b0 = data[pos];
            var b1 = data[pos + 1];
            double x = (b0 & 0x1f) * MitScale;
            double y = -(b1 & 0x1f) * MitScale;
            if ((b0 & 0x80) != 0)
                x = -x;
            if ((b1 & 0x80) != 0)
                y = -y;
            var ctrl = ((b0 & 0x60) >> 3) | ((b1 & 0x60) >> 5);
            if (ctrl is not (0b0000 or 0b0111 or 0b1000 or 0b1100))
                throw new InvalidDataException("MIT: unknown control record.");
            if (ctrl == 0b1000)
            {
                if (previousCtrl == 0b0111)
                    stitches.Push(absX, absY, EmbroideryCommand.ColorChange);
            }
            else
            {
                absX += x;
                absY += y;
                var command = ctrl switch
                {
                    0b1100 => EmbroideryCommand.Jump,
                    0b0000 => EmbroideryCommand.End,
                    _ => EmbroideryCommand.Stitch,
                };
                stitches.Push(absX, absY, command);
            }
            previousCtrl = ctrl;
        }
        var lastIdx = (stitches.Count - 1) * StitchStride;
        if (stitches.Count == 0 || (EmbroideryCommand)stitches.Data[lastIdx + 2] != EmbroideryCommand.End)
            stitches.Push(absX, absY, EmbroideryCommand.End);
        return new EmbroideryPattern(stitches.ToArray(), stitches.Count);
    }

    // Five-bit magnitudes and control bits pack into two-byte records scaled by two.
    public static byte[] Write(EmbroideryPattern pattern, string? variant = null)
    {
        var buf = new EmbroideryByteWriter(pattern.StitchCount * 4);
        double xx = 0, yy = 0;
        var lastCtrl = -1;
        for (var i = 0; i < pattern.StitchCount; i++)
        {
            var idx = i * StitchStride;
            var targetX = RoundInt(pattern.Stitches[idx]);
            var targetY = RoundInt(pattern.Stitches[idx + 1]);
            var command = (EmbroideryCommand)pattern.Stitches[idx + 2];
            var dx = targetX - xx;
            var dy = targetY - yy;
            switch (command)
            {
                case EmbroideryCommand.Stitch:
                case EmbroideryCommand.Jump:
                    var finalCtrl = command == EmbroideryCommand.Stitch ? 0b0111 : 0b1100;
                    while (Math.Abs(dx) > 62 || Math.Abs(dy) > 62)
                    {
                        var sx = Math.Clamp(RoundInt(dx / MitScale), -31, 31);
                        var sy = Math.Clamp(RoundInt(dy / MitScale), -31, 31);
                        WriteRecord(buf, sx, sy, 0b1100);
                        lastCtrl = 0b1100;
                        xx += sx * MitScale;
                        yy += sy * MitScale;
                        dx = targetX - xx;
                        dy = targetY - yy;
                    }
                    if (command == EmbroideryCommand.Stitch || dx != 0 || dy != 0)
                    {
                        var sx = Math.Clamp(RoundInt(dx / MitScale), -31, 31);
                        var sy = Math.Clamp(RoundInt(dy / MitScale), -31, 31);
                        WriteRecord(buf, sx, sy, finalCtrl);
                        lastCtrl = finalCtrl;
                        xx += sx * MitScale;
                        yy += sy * MitScale;
                    }
                    break;
                case EmbroideryCommand.ColorChange:
                case EmbroideryCommand.Stop:
                    if (lastCtrl != 0b0111)
                        WriteRecord(buf, 0, 0, 0b0111);
                    WriteRecord(buf, 0, 0, 0b1000);
                    lastCtrl = 0b1000;
                    break;
                case EmbroideryCommand.Trim:
                    WriteRecord(buf, 0, 0, 0b1100);
                    lastCtrl = 0b1100;
                    break;
                case EmbroideryCommand.SequinEject:
                case EmbroideryCommand.SequinMode:
                    break;
                case EmbroideryCommand.End:
                    WriteRecord(buf, 0, 0, 0b0000);
                    return buf.ToArray();
            }
        }
        WriteRecord(buf, 0, 0, 0b0000);
        return buf.ToArray();
    }

    private static void WriteRecord(EmbroideryByteWriter buf, int dxEnc, int dyEnc, int ctrl)
    {
        var b0 = Math.Abs(dxEnc) & 0x1f;
        var b1 = Math.Abs(dyEnc) & 0x1f;
        if (dxEnc < 0)
            b0 |= 0x80;

        // Reader defaults to negative Y, so positive Y sets bit 0x80.
        if (dyEnc > 0)
            b1 |= 0x80;
        b0 |= ((ctrl >> 2) & 0x03) << 5;
        b1 |= (ctrl & 0x03) << 5;
        buf.WriteBytes([(byte)b0, (byte)b1]);
    }
}
