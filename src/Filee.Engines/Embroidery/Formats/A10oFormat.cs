// Reads and writes Toyota A10O embroidery files.

using static Filee.Engines.Embroidery.EmbroideryHelpers;

namespace Filee.Engines.Embroidery.Formats;

/// <summary>A10O stores three-byte records; the reader picks the longer of direct and headered streams.</summary>
internal static class A10oFormat
{
    private const int MaxDelta = 255;

    public static EmbroideryPattern Read(byte[] data)
    {
        if (data.Length < 0x100 + 6 || data[0] != 0x87)
            throw new InvalidDataException("A10O: invalid header.");
        var stitches = ParseFrom(data, 0x100);
        return new EmbroideryPattern(stitches.ToArray(), stitches.Count);
    }

    // Headered files start stitches at 0x100 with a 0x8A start marker.
    public static byte[] Write(EmbroideryPattern pattern, string? variant = null)
    {
        var buf = new EmbroideryByteWriter(4096);
        buf.WriteBytes([0x87, 0x00, 0x00]);

        // An end marker at offset 0 prevents the direct-stream reader from parsing zero header padding as stitches.
        buf.WritePadding(0x100 - buf.Position);
        buf.WriteBytes([0x8a, 0x00, 0x00]);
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
                case EmbroideryCommand.Jump:
                case EmbroideryCommand.SequinEject:
                    xx = x;
                    yy = y;
                    var finalCmd = command == EmbroideryCommand.Stitch ? 0x00 : 0x10;
                    while (Math.Abs(dx) > MaxDelta || Math.Abs(dy) > MaxDelta)
                    {
                        var px = Math.Clamp(dx, -MaxDelta, MaxDelta);
                        var py = Math.Clamp(dy, -MaxDelta, MaxDelta);
                        WriteRecord(buf, px, py, 0x10);
                        dx -= px;
                        dy -= py;
                    }
                    if (command != EmbroideryCommand.Jump || dx != 0 || dy != 0)
                        WriteRecord(buf, dx, dy, finalCmd);
                    break;
                case EmbroideryCommand.Trim:
                    buf.WriteBytes([0x81, 0x00, 0x00]);
                    break;
                case EmbroideryCommand.ColorChange:
                case EmbroideryCommand.Stop:
                    if (dx != 0 || dy != 0)
                    {
                        xx = x;
                        yy = y;
                        while (Math.Abs(dx) > MaxDelta || Math.Abs(dy) > MaxDelta)
                        {
                            var px = Math.Clamp(dx, -MaxDelta, MaxDelta);
                            var py = Math.Clamp(dy, -MaxDelta, MaxDelta);
                            WriteRecord(buf, px, py, 0x10);
                            dx -= px;
                            dy -= py;
                        }
                        WriteRecord(buf, dx, dy, 0x10);
                    }
                    buf.WriteBytes([(byte)(command == EmbroideryCommand.ColorChange ? 0x85 : 0x82), 0x00, 0x00]);
                    break;
                case EmbroideryCommand.SequinMode:
                    break;

                // 0x87 terminates the stitch stream.
                case EmbroideryCommand.End:
                    buf.WriteBytes([0x87, 0x00, 0x00]);
                    return buf.ToArray();
            }
        }
        buf.WriteBytes([0x87, 0x00, 0x00]);
        return buf.ToArray();
    }

    private static EmbroideryStitchBuffer ParseFrom(byte[] data, int start)
    {
        var stitches = new EmbroideryStitchBuffer(Math.Max(1000, (int)Math.Ceiling((data.Length - start) / 3.0 * 1.1)));
        var pos = start;
        int x = 0, y = 0;
        var ended = false;
        if (pos + 2 >= data.Length || data[pos] != 0x8a)
            throw new InvalidDataException("A10O: start marker is missing.");
        pos += 3;

        // Records use [ctrl, abs(dy), abs(dx)] with sign bits in ctrl.
        while (pos + 2 < data.Length)
        {
            var ctrl = data[pos];
            var dy = -data[pos + 1];
            int dx = data[pos + 2];
            pos += 3;
            if ((ctrl & 0x80) == 0)
            {
                if ((ctrl & 0x0f) != 0)
                    throw new InvalidDataException("A10O: unknown control record.");
                if ((ctrl & 0x20) != 0)
                    dx = -dx;
                if ((ctrl & 0x40) != 0)
                    dy = -dy;
                x += dx;
                y += dy;
                stitches.Push(x, y, (ctrl & 0x10) != 0 ? EmbroideryCommand.Jump : EmbroideryCommand.Stitch);
                continue;
            }
            if (ctrl == 0x87)
            {
                ended = true;
                break;
            }
            var control = ctrl switch
            {
                0x85 => EmbroideryCommand.ColorChange,
                0x82 => EmbroideryCommand.Stop,
                0x81 => EmbroideryCommand.Trim,
                _ => (EmbroideryCommand?)null,
            };
            if (control is null)
                throw new InvalidDataException("A10O: unknown control record.");
            stitches.Push(x, y, control.Value);
        }
        if (!ended)
            throw new InvalidDataException("A10O: end record is missing.");
        stitches.Push(x, y, EmbroideryCommand.End);
        return stitches;
    }

    private static void WriteRecord(EmbroideryByteWriter buf, int dx, int dy, int cmd)
    {
        var ctrl = cmd;
        if (dx < 0)
            ctrl |= 0x20;
        if (dy >= 0)
            ctrl |= 0x40;
        buf.WriteU8(ctrl);
        buf.WriteU8(Math.Abs(dy));
        buf.WriteU8(Math.Abs(dx));
    }
}
