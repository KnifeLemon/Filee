// Reads and writes Tajima TBF embroidery files.

using static Filee.Engines.Embroidery.EmbroideryHelpers;

namespace Filee.Engines.Embroidery.Formats;

/// <summary>TBF stores a large ASCII header, thread colour blocks and signed stitch records.</summary>
internal static class TbfFormat
{
    private const int HeaderSize = 0x600;
    private const int MaxDelta = 127;

    public static EmbroideryPattern Read(byte[] data)
    {
        if (data.Length < HeaderSize)
            throw new InvalidDataException("TBF file too short.");
        var headerText = System.Text.Encoding.Latin1.GetString(data, 0, HeaderSize);
        if (!headerText.Contains("LA:", StringComparison.Ordinal) ||
            !headerText.Contains("DO:", StringComparison.Ordinal) ||
            !headerText.Contains("DA:", StringComparison.Ordinal))
            throw new InvalidDataException("TBF: invalid header.");
        var metadata = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        var name = ReadString(data, 0x83, 0x10).Trim();
        if (name.Length > 0)
            metadata["name"] = name;

        var hasShiftedDo = data[0x10a] == 'D' && data[0x10b] == 'O' && data[0x10c] == ':';
        var orderOffset = hasShiftedDo ? 0x10d : 0x10a;
        var threadOrder = data.AsSpan(orderOffset, 0x100);

        var hasShiftedDa = data[0x20e] == 'D' && data[0x20f] == 'A' && data[0x210] == ':';
        var threads = new List<EmbroideryThread>();
        var pos = hasShiftedDa ? 0x211 : 0x20e;
        while (pos < data.Length && data[pos] == 0x45)
        {
            pos++;
            if (pos + 3 >= data.Length)
                break;
            threads.Add(new EmbroideryThread(RgbToHex(data[pos], data[pos + 1], data[pos + 2])));
            pos += 4;
        }

        var stitches = new EmbroideryStitchBuffer(Math.Max(1000, (int)Math.Ceiling((data.Length - HeaderSize) / 3.0 * 1.1)));
        pos = HeaderSize;
        int x = 0, y = 0, needleIndex = 0, colorChangeCount = 0;
        var ended = false;
        while (pos + 2 < data.Length)
        {
            var ctrl = data[pos + 2];
            var dx = ReadS8(data, pos);
            var dy = -ReadS8(data, pos + 1);
            pos += 3;
            if (ctrl == 0x80)
            {
                x += dx;
                y += dy;
                stitches.Push(x, y, EmbroideryCommand.Stitch);
                continue;
            }
            if (ctrl == 0x81)
            {
                x += dx;
                y += dy;
                var needleVal = needleIndex < threadOrder.Length ? threadOrder[needleIndex] : 0;
                needleIndex++;
                if (needleVal == 0)
                    stitches.Push(x, y, EmbroideryCommand.Stop);
                else
                {
                    stitches.Push(x, y, EmbroideryCommand.ColorChange);
                    colorChangeCount++;
                }
                continue;
            }
            if (ctrl == 0x90)
            {
                if (dx == 0 && dy == 0)
                {
                    stitches.Push(x, y, EmbroideryCommand.Trim);
                }
                else
                {
                    x += dx;
                    y += dy;
                    stitches.Push(x, y, EmbroideryCommand.Jump);
                }
                continue;
            }
            if (ctrl == 0x40)
            {
                x += dx;
                y += dy;
                stitches.Push(x, y, EmbroideryCommand.Stop);
                continue;
            }
            if (ctrl == 0x86)
            {
                stitches.Push(x, y, EmbroideryCommand.Trim);
                continue;
            }
            if (ctrl == 0x8f && dx == 0 && dy == 0)
            {
                ended = true;
                break;
            }
            throw new InvalidDataException("TBF: unknown control record.");
        }
        if (!ended)
            throw new InvalidDataException("TBF: end record is missing.");
        stitches.Push(x, y, EmbroideryCommand.End);

        // Thread order maps the used colour stops through the machine rack.
        var order = threadOrder.ToArray();
        var usedCount = Math.Max(1, colorChangeCount + 1);
        var activeThreads = threads.Count > usedCount
            ? Enumerable.Range(0, usedCount).Select(i =>
            {
                var slot = i < order.Length ? order[i] : 0;
                return slot > 0 && slot <= threads.Count ? threads[slot - 1] : threads[i % threads.Count];
            }).ToList()
            : threads;
        return new EmbroideryPattern(stitches.ToArray(), stitches.Count, activeThreads, metadata);
    }

    // 0x000-0x5FF holds version, header, DO order, DA colours and padding.
    public static byte[] Write(EmbroideryPattern pattern, string? variant = null)
    {
        var stitchOnly = 0;
        var colorChanges = 0;
        var lastX = 0;
        var lastY = 0;
        for (var i = 0; i < pattern.StitchCount; i++)
        {
            var idx = i * StitchStride;
            var command = (EmbroideryCommand)pattern.Stitches[idx + 2];
            if (command == EmbroideryCommand.Stitch)
            {
                stitchOnly++;
                lastX = RoundInt(pattern.Stitches[idx]);
                lastY = RoundInt(pattern.Stitches[idx + 1]);
            }
            else if (command is EmbroideryCommand.ColorChange or EmbroideryCommand.Stop)
            {
                colorChanges++;
            }
        }
        var name = pattern.Name.Length > 16 ? pattern.Name[..16] : pattern.Name;
        var bounds = pattern.Bounds;
        var posX = Math.Max(0, RoundInt(bounds.MaxX));
        var negX = Math.Max(0, -RoundInt(bounds.MinX));
        var posY = Math.Max(0, RoundInt(bounds.MaxY));
        var negY = Math.Max(0, -RoundInt(bounds.MinY));
        var ax = lastX;
        var ay = -lastY;

        var buf = new EmbroideryByteWriter(131072);
        buf.WriteString("3.00");
        buf.WritePadding(0x80 - buf.Position, 0x20);
        buf.WriteString($"LA:{name.PadRight(16)}\r");
        buf.WriteString($"ST:{stitchOnly.ToString().PadLeft(7)}\r");
        buf.WriteString($"CO:{colorChanges.ToString().PadLeft(3)}\r");
        buf.WriteString($"+X:{(posX % 100000).ToString().PadLeft(5)}\r");
        buf.WriteString($"-X:{(negX % 100000).ToString().PadLeft(5)}\r");
        buf.WriteString($"+Y:{(posY % 100000).ToString().PadLeft(5)}\r");
        buf.WriteString($"-Y:{(negY % 100000).ToString().PadLeft(5)}\r");
        buf.WriteString($"AX:{(ax >= 0 ? "+" : "-")}{Math.Abs(ax) % 100000:D5}\r");
        buf.WriteString($"AY:{(ay >= 0 ? "+" : "-")}{Math.Abs(ay) % 100000:D5}\r");
        buf.WriteString($"TP:{"EG/".PadRight(32)}\r");
        buf.WriteString("JC:3\r");
        buf.WritePadding(0x107 - buf.Position, 0x20);

        buf.WriteString("DO:");
        var threadOrder = new byte[256];
        var needleIdx = 0;

        // DO needle order records every colour change across 15 wrapping needles.
        for (var i = 0; i < pattern.StitchCount && needleIdx < 256; i++)
        {
            if ((EmbroideryCommand)pattern.Stitches[i * StitchStride + 2] == EmbroideryCommand.ColorChange)
                threadOrder[needleIdx++] = (byte)((needleIdx + 1) & 0xff);
        }
        buf.WriteBytes(threadOrder);
        buf.WriteU8(0x0d);
        buf.WriteString("DA:");
        foreach (var thread in pattern.Threads)
        {
            var (r, g, b) = EmbroideryWriterHelpers.ThreadToRgb(thread);
            buf.WriteBytes([0x45, (byte)r, (byte)g, (byte)b, 0x20]);
        }
        buf.WritePadding(0x376 - buf.Position, 0x20);
        buf.WriteBytes([0x0d, 0x1a]);
        buf.WritePadding(HeaderSize - buf.Position, 0x20);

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
                    WriteSplit(buf, dx, dy, 0x80);
                    xx = x;
                    yy = y;
                    break;
                case EmbroideryCommand.Jump:
                    if (dx != 0 || dy != 0)
                        WriteSplit(buf, dx, dy, 0x90);
                    xx = x;
                    yy = y;
                    break;
                case EmbroideryCommand.Trim:
                    WriteRecord(buf, 0, 0, 0x86);
                    break;
                case EmbroideryCommand.Stop:
                    WriteSplit(buf, dx, dy, 0x40);
                    xx = x;
                    yy = y;
                    break;
                case EmbroideryCommand.ColorChange:
                    WriteSplit(buf, dx, dy, 0x81);
                    xx = x;
                    yy = y;
                    break;
                case EmbroideryCommand.SequinEject:
                    WriteSplit(buf, dx, dy, 0x90);
                    xx = x;
                    yy = y;
                    break;
                case EmbroideryCommand.SequinMode:
                    break;
                case EmbroideryCommand.End:
                    WriteRecord(buf, 0, 0, 0x8f);
                    buf.WriteU8(0x1a);
                    return buf.ToArray();
            }
        }
        buf.WriteU8(0x1a);
        return buf.ToArray();
    }

    // Three-byte records hold signed X, negated signed Y and a control code.
    private static void WriteRecord(EmbroideryByteWriter buf, int dx, int dy, int cmd)
    {
        buf.WriteU8(dx & 0xff);
        buf.WriteU8(-dy & 0xff);
        buf.WriteU8(cmd);
    }

    private static void WriteSplit(EmbroideryByteWriter buf, int dx, int dy, int finalCmd) =>
        EmbroideryWriterHelpers.ForEachSplitDelta(dx, dy, MaxDelta, finalCmd == 0x90, (sx, sy, jump) =>
            WriteRecord(buf, RoundInt(sx), RoundInt(sy), jump ? 0x90 : finalCmd));
}
