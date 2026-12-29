// Reads and writes Zangs ZHS embroidery files.

using System.Text;
using static Filee.Engines.Embroidery.EmbroideryHelpers;

namespace Filee.Engines.Embroidery.Formats;

/// <summary>ZHS interleaves X and Y delta bits across two bytes per three-byte record.</summary>
internal static class ZhsFormat
{
    private const int ColorHeaderMin = 0x17;
    private const int StitchStartOffset = 0x0f;
    private const int ColorHeaderOffsetPosition = 0x13;
    private const int MaxDelta = 127;

    public static EmbroideryPattern Read(byte[] data)
    {
        if (data.Length < ColorHeaderMin)
            throw new InvalidDataException("ZHS file too short.");
        var stitchStart = CheckedOffset(ReadU32LE(data, StitchStartOffset), data.Length - 1);
        var headerStart = CheckedOffset(ReadU32LE(data, ColorHeaderOffsetPosition), data.Length - 1);
        if (stitchStart < ColorHeaderMin || stitchStart >= headerStart || headerStart >= data.Length)
            throw new InvalidDataException("ZHS: invalid offset.");
        var threads = new List<EmbroideryThread>();
        var hpos = headerStart;
        var colorCount = ReadU8(data, hpos++);
        if (colorCount * 3 > data.Length - hpos)
            throw new InvalidDataException("ZHS: colour table truncated.");
        for (var i = 0; i < colorCount; i++)
        {
            threads.Add(new EmbroideryThread(RgbToHex(data[hpos], data[hpos + 1], data[hpos + 2])));
            hpos += 3;
        }
        if (hpos + 2 <= data.Length)
        {
            var strLen = ReadU16LE(data, hpos);
            hpos += 2;
            if (hpos + strLen <= data.Length)
            {
                var raw = new UTF8Encoding(false, false).GetString(data, hpos, strLen);
                var parts = raw.Split("&$");
                for (var i = 1; i < parts.Length && i - 1 < threads.Count; i++)
                {
                    var fields = parts[i].Split("&#");
                    var thread = threads[i - 1];
                    if (fields[0].Length > 0)
                        threads[i - 1] = thread with { Catalog = fields[0] };
                    if (fields.Length > 1 && fields[1].Length > 0)
                        threads[i - 1] = threads[i - 1] with { Name = fields[1] };
                }
            }
        }
        var stitches = new EmbroideryStitchBuffer(Math.Max(1000, (int)Math.Ceiling((headerStart - stitchStart) / 3.0 * 1.1)));
        var pos = stitchStart;
        int curX = 0, curY = 0, accX = 0, accY = 0;
        var ended = false;
        while (pos + 2 < headerStart)
        {
            var ctrl = data[pos];
            var b1 = data[pos + 1];
            var b2 = data[pos + 2];
            pos += 3;
            if (ctrl == 0x10)
                continue;
            if (ctrl == 0x80)
            {
                ended = true;
                break;
            }
            if (ctrl is not (0x41 or 0x02 or 0x01 or 0x04))
                throw new InvalidDataException("ZHS: unknown control record.");
            int xRaw = (b1 & 0x01) | (b2 & 0x02) | (b1 & 0x04) | (b2 & 0x08) |
                       (b1 & 0x10) | (b2 & 0x20) | (b1 & 0x40) | (b2 & 0x80);
            int yRaw = (b2 & 0x01) | (b1 & 0x02) | (b2 & 0x04) | (b1 & 0x08) |
                       (b2 & 0x10) | (b1 & 0x20) | (b2 & 0x40) | (b1 & 0x80);
            var xd = (sbyte)xRaw;
            var yd = (sbyte)yRaw;
            if (xd >= 63) xd++;
            if (xd <= -63) xd--;
            if (yd >= 63) yd++;
            if (yd <= -63) yd--;

            // Deltas accumulate until a stitch, jump or colour-change control.
            accX += xd;
            accY += yd;
            if (ctrl == 0x41)
                continue;
            if (ctrl is 0x02 or 0x01)
            {
                curX += accX;
                curY += accY;
                stitches.Push(curX, -curY, ctrl == 0x02 ? EmbroideryCommand.Stitch : EmbroideryCommand.Jump);
                accX = 0;
                accY = 0;
                continue;
            }
            accX = 0;
            accY = 0;
            stitches.Push(curX, -curY, EmbroideryCommand.ColorChange);
        }
        if (!ended)
            throw new InvalidDataException("ZHS: end record is missing.");
        stitches.Push(curX, -curY, EmbroideryCommand.End);
        return new EmbroideryPattern(stitches.ToArray(), stitches.Count, threads);
    }

    // Records interleave X and Y bits across two bytes after a 24-byte header.
    public static byte[] Write(EmbroideryPattern pattern, string? variant = null)
    {
        var stitchBuf = new EmbroideryByteWriter();
        int xx = 0, yy = 0;
        for (var i = 0; i < pattern.StitchCount; i++)
        {
            var idx = i * StitchStride;
            var x = RoundInt(pattern.Stitches[idx]);
            var y = RoundInt(pattern.Stitches[idx + 1]);
            var command = (EmbroideryCommand)pattern.Stitches[idx + 2];
            if (command == EmbroideryCommand.End)
                break;
            var dx = x - xx;
            var dy = y - yy;
            switch (command)
            {
                case EmbroideryCommand.Trim:
                case EmbroideryCommand.SequinMode:
                case EmbroideryCommand.SequinEject:
                    break;
                case EmbroideryCommand.Stitch:
                    WriteDelta(stitchBuf, 0x02, dx, dy);
                    xx = x;
                    yy = y;
                    break;
                case EmbroideryCommand.Jump:
                    WriteDelta(stitchBuf, 0x01, dx, dy);
                    xx = x;
                    yy = y;
                    break;
                case EmbroideryCommand.ColorChange:
                case EmbroideryCommand.Stop:
                    if (dx != 0 || dy != 0)
                    {
                        WriteDelta(stitchBuf, 0x01, dx, dy);
                        xx = x;
                        yy = y;
                    }
                    WriteRecord(stitchBuf, 0x04, 0, 0);
                    break;
            }
        }
        WriteRecord(stitchBuf, 0x80, 0, 0);

        var colorCount = 0;
        var seenFirstStitch = false;
        for (var i = 0; i < pattern.StitchCount; i++)
        {
            var command = (EmbroideryCommand)pattern.Stitches[i * StitchStride + 2];
            if (!seenFirstStitch && command == EmbroideryCommand.Stitch)
            {
                colorCount = 1;
                seenFirstStitch = true;
            }
            if (command is EmbroideryCommand.ColorChange or EmbroideryCommand.Stop)
                colorCount++;
        }
        if (colorCount == 0)
            colorCount = 1;

        var colorBuf = new EmbroideryByteWriter();
        colorBuf.WriteU8(colorCount);
        for (var i = 0; i < colorCount; i++)
        {
            var thread = i < pattern.Threads.Count ? pattern.Threads[i] : new EmbroideryThread("#000000");
            var (r, g, b) = EmbroideryWriterHelpers.ThreadToRgb(thread);
            colorBuf.WriteBytes([(byte)r, (byte)g, (byte)b]);
        }
        colorBuf.WriteU16LE(0);

        const int stitchStart = 24;
        var stitchBytes = stitchBuf.ToArray();
        var output = new EmbroideryByteWriter();
        output.WritePadding(stitchStart);
        output.PatchU32LE(StitchStartOffset, stitchStart);
        output.PatchU32LE(ColorHeaderOffsetPosition, stitchStart + stitchBytes.Length);
        output.WriteBytes(stitchBytes);
        output.WriteBytes(colorBuf.ToArray());
        return output.ToArray();
    }

    // Bit interleaving puts X-even and Y-odd bits into the first byte.
    private static void WriteRecord(EmbroideryByteWriter buf, int ctrl, int dx, int dy)
    {
        int xRaw = dx >= 63 ? dx - 1 : dx <= -63 ? dx + 1 : dx;
        int yRaw = -dy >= 63 ? -dy - 1 : -dy <= -63 ? -dy + 1 : -dy;
        xRaw = Math.Clamp(xRaw, -128, 127);
        yRaw = Math.Clamp(yRaw, -128, 127);
        var xu = xRaw < 0 ? xRaw + 256 : xRaw;
        var yu = yRaw < 0 ? yRaw + 256 : yRaw;
        var b1 = (xu & 0x01) | (yu & 0x02) | (xu & 0x04) | (yu & 0x08) |
                 (xu & 0x10) | (yu & 0x20) | (xu & 0x40) | (yu & 0x80);
        var b2 = (yu & 0x01) | (xu & 0x02) | (yu & 0x04) | (xu & 0x08) |
                 (yu & 0x10) | (xu & 0x20) | (yu & 0x40) | (xu & 0x80);
        buf.WriteBytes([(byte)ctrl, (byte)b1, (byte)b2]);
    }

    private static void WriteDelta(EmbroideryByteWriter buf, int ctrl, int dx, int dy)
    {
        while (Math.Abs(dx) > MaxDelta || Math.Abs(dy) > MaxDelta)
        {
            var px = Math.Clamp(dx, -MaxDelta, MaxDelta);
            var py = Math.Clamp(dy, -MaxDelta, MaxDelta);
            WriteRecord(buf, 0x41, px, py);
            dx -= px;
            dy -= py;
        }

        // Oversized moves chain 0x41 accumulation records before the final command.
        WriteRecord(buf, ctrl, dx, dy);
    }
}
