// Reads and writes Mitsubishi HD (.101) embroidery files.

using static Filee.Engines.Embroidery.EmbroideryHelpers;

namespace Filee.Engines.Embroidery.Formats;

/// <summary>Mitsubishi 101 stores four-byte records with offset-magnitude axis deltas.</summary>
internal static class Mitsubishi101Format
{
    private const int HeaderSize = 4;
    private const int RecordSize = 4;
    private const int MaxDelta = 127;

    public static EmbroideryPattern Read(byte[] data)
    {
        if (data.Length < HeaderSize + RecordSize + 2 || data[0] != 0x83 || data[1] != 0)
            throw new InvalidDataException("Mitsubishi 101: invalid header.");
        var stitches = new EmbroideryStitchBuffer(Math.Max(1024, (data.Length - HeaderSize) / RecordSize + 8));
        int x = 0, y = 0, colorChanges = 0;
        var ended = false;
        for (var pos = HeaderSize; pos + RecordSize <= data.Length; pos += RecordSize)
        {
            var ctrl = data[pos];
            if (data[pos + 1] != 0)
                throw new InvalidDataException("Mitsubishi 101: invalid control record.");
            if (ctrl == 0x1f)
            {
                for (var tail = pos + RecordSize; tail < data.Length; tail++)
                    if (data[tail] != 0)
                        throw new InvalidDataException("Mitsubishi 101: trailing data after end record.");
                stitches.Push(x, y, EmbroideryCommand.End);
                ended = true;
                break;
            }
            var dx = AxisDelta(data[pos + 2]);
            var dy = AxisDelta(data[pos + 3]);
            switch (ctrl)
            {
                case 0x83:
                    x += dx;
                    y += dy;
                    stitches.Push(x, y, EmbroideryCommand.Jump);
                    break;
                case 0x82:
                    stitches.Push(x, y, EmbroideryCommand.Trim);
                    break;
                case 0x84:
                    colorChanges++;
                    stitches.Push(x, y, EmbroideryCommand.ColorChange);
                    break;
                case 0x81:
                case 0xa1:
                case 0xc1:
                case 0xe1:
                    x += dx;
                    y += dy;
                    stitches.Push(x, y, EmbroideryCommand.Stitch);
                    break;
                default:
                    throw new InvalidDataException("Mitsubishi 101: unknown control record.");
            }
        }
        if (!ended)
            throw new InvalidDataException("Mitsubishi 101: end record is missing.");
        var threads = Enumerable.Range(0, colorChanges + 1)
            .Select(i => new EmbroideryThread(DefaultThreadColors[i % DefaultThreadColors.Length], $"Thread {i + 1}"))
            .ToList();
        return new EmbroideryPattern(stitches.ToArray(), stitches.Count, threads);
    }

    // Sign-magnitude axis bytes use 0x80 plus magnitude for negative deltas.
    public static byte[] Write(EmbroideryPattern pattern, string? variant = null)
    {
        var output = new EmbroideryByteWriter(8 + pattern.StitchCount * 4);
        output.WriteBytes([0x83, 0x00, 0x00, 0x00]);
        int px = 0, py = 0;
        void Push(int ctrl, int dx, int dy)
        {
            output.WriteU8(ctrl);
            output.WriteU8(0);
            output.WriteU8(AxisByte(dx));
            output.WriteU8(AxisByte(dy));
        }
        for (var i = 0; i < pattern.StitchCount; i++)
        {
            var idx = i * StitchStride;
            var x = RoundInt(pattern.Stitches[idx]);
            var y = RoundInt(pattern.Stitches[idx + 1]);
            var command = (EmbroideryCommand)pattern.Stitches[idx + 2];
            if (command == EmbroideryCommand.End)
                break;
            if (command == EmbroideryCommand.Trim)
            {
                Push(0x82, 0, 0);
                continue;
            }
            if (command is EmbroideryCommand.ColorChange or EmbroideryCommand.Stop)
            {
                Push(0x84, 0, 0);
                continue;
            }
            if (command != EmbroideryCommand.Stitch && command != EmbroideryCommand.Jump)
                continue;
            var dx = x - px;
            var dy = y - py;
            var ctrl = command == EmbroideryCommand.Jump ? 0x83 : 0x81;
            while (Math.Abs(dx) > MaxDelta || Math.Abs(dy) > MaxDelta)
            {
                var sx = Math.Clamp(dx, -MaxDelta, MaxDelta);
                var sy = Math.Clamp(dy, -MaxDelta, MaxDelta);
                Push(ctrl, sx, sy);
                dx -= sx;
                dy -= sy;
            }
            Push(ctrl, dx, dy);
            px = x;
            py = y;
        }
        output.WriteBytes([0x1f, 0x00, 0x00, 0x00, 0x00, 0x00]);
        return output.ToArray();
    }

    // Offset-magnitude encoding puts the sign in bit 7 of each axis byte.
    private static int AxisDelta(byte value) => value >= 0x80 ? -(value - 0x80) : value;

    private static int AxisByte(int delta) =>
        delta < 0 ? 0x80 + Math.Min(-delta, MaxDelta) : Math.Min(delta, MaxDelta);
}
