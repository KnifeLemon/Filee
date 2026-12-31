// Reads and writes Pfaff PCD, PCQ and PCS embroidery files.

using static Filee.Engines.Embroidery.EmbroideryHelpers;

namespace Filee.Engines.Embroidery.Formats;

/// <summary>PC-family files use absolute 24-bit Pfaff coordinates scaled by 5/3.</summary>
internal static class PcdFormat
{
    private const int ColorSlots = 16;
    private const int Version = 0x32;
    private const int TrailerBytes = 5;
    private const int SmallHoopEdge = 800;

    public static EmbroideryPattern Read(byte[] data)
    {
        if (data.Length < 4 + ColorSlots * 4 + 2 || data[0] != Version || data[2] != 0x10 || data[3] != 0x00)
            throw new InvalidDataException("PCD: invalid header.");
        var pos = 2;
        var colorCount = ReadU16LE(data, pos);
        pos += 2;
        if (colorCount > ColorSlots)
            throw new InvalidDataException("PCD: invalid colour count.");
        var rawThreads = new List<EmbroideryThread>();
        for (var i = 0; i < colorCount; i++)
        {
            rawThreads.Add(new EmbroideryThread(RgbToHex(data[pos], data[pos + 1], data[pos + 2])));
            pos += 4;
        }
        pos += 2;

        var stitches = new EmbroideryStitchBuffer(Math.Max(1000, (data.Length - pos) / 9 + 8));
        var colorChangeCount = 0;
        double x = 0, y = 0;
        while (pos + 8 < data.Length)
        {
            if (data[pos] != 0)
                throw new InvalidDataException("PCD: invalid record padding.");
            pos += 1;
            x = ReadS24LE(data, pos) * PcScale;
            pos += 3;
            if (data[pos] != 0)
                throw new InvalidDataException("PCD: invalid record padding.");
            pos += 1;
            y = -(ReadS24LE(data, pos) * PcScale);
            pos += 3;
            var ctrl = data[pos++];
            if (ctrl == 0x00)
            {
                stitches.Push(x, y, EmbroideryCommand.Stitch);
                continue;
            }
            if (ctrl is 0x01 or 0x03)
            {
                if (stitches.Count > 0)
                {
                    stitches.Push(x, y, EmbroideryCommand.ColorChange);
                    colorChangeCount++;
                }
                continue;
            }
            if (ctrl == 0x04)
            {
                stitches.Push(x, y, EmbroideryCommand.Jump);
                continue;
            }
            throw new InvalidDataException("PCD: unknown control record.");
        }
        stitches.Push(x, y, EmbroideryCommand.End);
        return new EmbroideryPattern(stitches.ToArray(), stitches.Count, rawThreads.Take(Math.Max(1, colorChangeCount + 1)).ToList());
    }

    // Sixteen fixed colour slots precede absolute 24-bit records around pad bytes.
    public static byte[] Write(EmbroideryPattern pattern, string? variant = null)
    {
        var buf = new EmbroideryByteWriter(4 + ColorSlots * 4 + 2 + pattern.StitchCount * 9);
        var designSize = Math.Max(pattern.Bounds.MaxX - pattern.Bounds.MinX, pattern.Bounds.MaxY - pattern.Bounds.MinY);
        buf.WriteU8(Version);
        buf.WriteU8(designSize <= SmallHoopEdge ? 2 : 3);
        buf.WriteU16LE(ColorSlots);
        for (var i = 0; i < ColorSlots; i++)
        {
            if (i < pattern.Threads.Count)
            {
                var (r, g, b) = EmbroideryWriterHelpers.ThreadToRgb(pattern.Threads[i]);
                buf.WriteBytes([(byte)r, (byte)g, (byte)b, 0x00]);
            }
            else
            {
                buf.WritePadding(4);
            }
        }
        var stitchRecords = 0;
        for (var i = 0; i < pattern.StitchCount; i++)
            if ((EmbroideryCommand)pattern.Stitches[i * StitchStride + 2] == EmbroideryCommand.Stitch)
                stitchRecords++;
        buf.WriteU16LE(stitchRecords);

        var firstCmd = pattern.StitchCount > 0 ? (EmbroideryCommand)pattern.Stitches[2] : EmbroideryCommand.End;
        if (firstCmd != EmbroideryCommand.ColorChange || pattern.Stitches[0] != 0 || pattern.Stitches[1] != 0)
            WriteRecord(buf, 0, 0, 0x03);

        for (var i = 0; i < pattern.StitchCount; i++)
        {
            var idx = i * StitchStride;
            var x = pattern.Stitches[idx];
            var y = pattern.Stitches[idx + 1];
            var command = (EmbroideryCommand)pattern.Stitches[idx + 2];
            if (command is EmbroideryCommand.End or EmbroideryCommand.SequinMode)
                continue;
            var ctrl = command switch
            {
                EmbroideryCommand.ColorChange or EmbroideryCommand.Stop => 0x03,
                EmbroideryCommand.Jump or EmbroideryCommand.Trim or EmbroideryCommand.SequinEject => 0x04,
                _ => 0x00,
            };
            WriteRecord(buf, x, y, ctrl);
        }
        buf.WritePadding(TrailerBytes);
        return buf.ToArray();
    }

    // Pfaff internal coordinates divide by 5/3 and negate Y on write.
    private static void WriteRecord(EmbroideryByteWriter buf, double x, double y, int ctrl)
    {
        var px = RoundInt(x / PcScale);
        var py = RoundInt(-y / PcScale);
        buf.WriteU8(0x00);
        buf.WriteU24LE(EmbroideryWriterHelpers.EncodeSigned24(px));
        buf.WriteU8(0x00);
        buf.WriteU24LE(EmbroideryWriterHelpers.EncodeSigned24(py));
        buf.WriteU8(ctrl);
    }
}
