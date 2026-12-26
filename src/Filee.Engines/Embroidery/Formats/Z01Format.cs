// Reads and writes ZSK TC Z01 embroidery files.

using static Filee.Engines.Embroidery.EmbroideryHelpers;

namespace Filee.Engines.Embroidery.Formats;

/// <summary>Z01 stores 76-byte colour entries before three-byte stitch records.</summary>
internal static class Z01Format
{
    private const int HeaderSize = 0x1cd;
    private const int ColorEntrySize = 76;
    private const int MaxColors = 15;
    private const int MaxDelta = 255;

    public static EmbroideryPattern Read(byte[] data)
    {
        if (data.Length < 6 || data[0] != 0xf0)
            throw new InvalidDataException("Z01: invalid header.");
        var tableOffset = 3 + ReadU16BE(data, 1);
        if (tableOffset > data.Length)
            throw new InvalidDataException("Z01: invalid colour table offset.");
        var threads = new List<EmbroideryThread>();
        var pos = tableOffset;
        while (pos + ColorEntrySize <= data.Length && IsColorEntry(data, pos))
        {
            threads.Add(ReadColor(data, pos));
            pos += ColorEntrySize;
        }
        if (threads.Count == 0)
            throw new InvalidDataException("Z01: no colour entries found.");
        var stitches = new EmbroideryStitchBuffer(Math.Max(1024, (data.Length - pos) / 3 + 8));
        int x = 0, y = 0, maxNeedle = 0;
        var ended = false;
        while (pos + 2 < data.Length)
        {
            var ctrl = data[pos];
            var rawX = data[pos + 1];
            var rawY = data[pos + 2];
            pos += 3;
            if (ctrl == 0x20)
            {
                if (rawX == 0xff)
                {
                    if (rawY != 0)
                        throw new InvalidDataException("Z01: invalid end record.");
                    ended = true;
                    break;
                }
                if (rawX == 0x02)
                {
                    stitches.Push(x, y, EmbroideryCommand.Trim);
                }
                else
                {
                    maxNeedle = Math.Max(maxNeedle, rawY);
                    stitches.Push(x, y, EmbroideryCommand.ColorChange);
                }
                continue;
            }
            if ((ctrl & ~0x0e) != 0)
                throw new InvalidDataException("Z01: unknown control record.");
            var dx = (ctrl & 0x08) != 0 ? -rawX : rawX;
            var dy = (ctrl & 0x04) != 0 ? -rawY : rawY;
            x += dx;
            y += dy;
            stitches.Push(x, y, (ctrl & 0x02) != 0 ? EmbroideryCommand.Jump : EmbroideryCommand.Stitch);
        }
        if (!ended)
            throw new InvalidDataException("Z01: end record is missing.");
        stitches.Push(x, y, EmbroideryCommand.End);
        var used = maxNeedle > 0 ? threads.Skip(1).Take(maxNeedle) : threads.Skip(1);
        return new EmbroideryPattern(stitches.ToArray(), stitches.Count, used.ToList());
    }

    // 0x1CD header holds name, version and machine label before 76-byte colour entries.
    public static byte[] Write(EmbroideryPattern pattern, string? variant = null)
    {
        var colors = pattern.Threads.Take(MaxColors).ToList();
        var stitchStart = HeaderSize + (colors.Count + 1) * ColorEntrySize;
        var header = new EmbroideryByteWriter(HeaderSize);
        header.WriteU8(0xf0);
        header.WriteU16BE(HeaderSize - 3);
        header.WritePadding(0x18 - 3, 0x20);
        var name = pattern.Name.Length > 24 ? pattern.Name[..24] : pattern.Name;
        header.WriteStringPadded(name, 24, 0x20);
        header.WritePadding(0x92 - 0x30, 0x20);
        header.WriteStringPadded("01.00", 16, 0x20);
        header.WritePadding(0xfa - 0xa2, 0x20);
        header.WriteStringPadded("STANDARD", 10, 0x20);
        header.WriteBytes([0x00, 0x00]);
        const string stamp = "01.01.200001:00";
        for (var i = 0; i < 3; i++)
            header.WriteStringPadded(stamp, 16, 0x20);
        header.WriteU8(0);
        header.WriteU32LE(3);
        header.WritePadding(Math.Max(0, HeaderSize - header.Position), 0x20);

        var output = new EmbroideryByteWriter(stitchStart + Math.Max(64, pattern.StitchCount * 3));
        output.WriteBytes(header.ToArray());
        WriteColorEntry(output, 0, (0, 0, 0), "");
        for (var i = 0; i < colors.Count; i++)
            WriteColorEntry(output, i + 1, EmbroideryWriterHelpers.ThreadToRgb(colors[i]), colors[i].Name ?? "");

        int px = 0, py = 0, needle = 2;

        // Control 0x20 flags needle changes, trims and the 0xFF end marker.
        void PushMove(int dx, int dy, bool jump)
        {
            var ctrl = jump ? 0x02 : 0x00;
            if (dx < 0) { dx = -dx; ctrl |= 0x08; }
            if (dy < 0) { dy = -dy; ctrl |= 0x04; }
            output.WriteU8(ctrl);
            output.WriteU8(dx);
            output.WriteU8(dy);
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
                output.WriteBytes([0x20, 0x02, 0x00]);
                continue;
            }
            if (command is EmbroideryCommand.ColorChange or EmbroideryCommand.Stop)
            {

                // Needle numbers cycle from 2 through 15 and back to 1.
                output.WriteBytes([0x20, 0x00, (byte)needle]);
                needle = needle >= MaxColors ? 1 : needle + 1;
                continue;
            }
            if (command != EmbroideryCommand.Stitch && command != EmbroideryCommand.Jump)
                continue;
            var dx = x - px;
            var dy = y - py;
            var jump = command == EmbroideryCommand.Jump;
            while (Math.Abs(dx) > MaxDelta || Math.Abs(dy) > MaxDelta)
            {
                var sx = Math.Clamp(dx, -MaxDelta, MaxDelta);
                var sy = Math.Clamp(dy, -MaxDelta, MaxDelta);
                PushMove(sx, sy, true);
                dx -= sx;
                dy -= sy;
            }
            PushMove(dx, dy, jump);
            px = x;
            py = y;
        }
        output.WriteBytes([0x20, 0xff, 0x00]);
        return output.ToArray();
    }

    private static bool IsColorEntry(byte[] data, int offset) =>
        offset + 9 <= data.Length && data[offset] == 0xf0 && data[offset + 1] == 0x00 &&
        data[offset + 2] == 0x49 && data[offset + 3] == 0x02;

    private static EmbroideryThread ReadColor(byte[] data, int offset)
    {
        var r = ReadU8(data, offset + 6);
        var g = ReadU8(data, offset + 7);
        var b = ReadU8(data, offset + 8);
        var name = "";
        for (var i = 0; i < 44; i++)
        {
            var ch = data[offset + 9 + i];
            if (ch is 0 or 0x20)
                break;
            name += (char)ch;
        }
        return new EmbroideryThread(RgbToHex(r, g, b), name.Length > 0 ? name : $"Thread {ReadU16BE(data, offset + 4)}");
    }

    // Each colour entry begins with F0 00 49 02 and a U16BE needle number.
    private static void WriteColorEntry(EmbroideryByteWriter output, int index, (int R, int G, int B) rgb, string name)
    {
        output.WriteBytes([0xf0, 0x00, 0x49, 0x02]);
        output.WriteU16BE(index);
        output.WriteBytes([(byte)rgb.R, (byte)rgb.G, (byte)rgb.B]);
        output.WriteStringPadded(name.Length > 44 ? name[..44] : name, 44, 0x20);
        output.WriteBytes([0x00, 0x00]);
        output.WritePadding(21, 0x20);
    }
}
