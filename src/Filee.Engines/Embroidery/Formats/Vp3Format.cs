// Reads and writes Pfaff VP3 embroidery files.

using System.Text;
using static Filee.Engines.Embroidery.EmbroideryHelpers;

namespace Filee.Engines.Embroidery.Formats;

/// <summary>VP3 stores big-endian block lengths, colour descriptors and signed delta stitches.</summary>
internal static class Vp3Format
{
    private sealed record ColorBlock(List<(double X, double Y, EmbroideryCommand Command)> Stitches, EmbroideryThread Thread);

    public static EmbroideryPattern Read(byte[] data)
    {
        if (data.Length < 16 || ReadString(data, 0, 5) != "%vsm%")
            throw new InvalidDataException("Not a valid VP3 file (bad magic).");
        var threads = new List<EmbroideryThread>();
        var metadata = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        var stitches = new EmbroideryStitchBuffer(50000);

        // Header skips producer and note strings before reaching the colour count.
        var pos = 6;
        pos = SkipString(data, pos);
        pos += 7;
        pos = SkipString(data, pos);
        pos += 32;
        var centerX = ReadS32BE(data, pos) / 100.0;
        pos += 4;
        var centerY = -ReadS32BE(data, pos) / 100.0;
        pos += 4;
        pos += 27;
        pos = SkipString(data, pos);
        pos += 24;
        pos = SkipString(data, pos);
        var colorCount = ReadU16BE(data, pos);
        pos += 2;

        for (var i = 0; i < colorCount; i++)
        {
            pos += 3;
            var distToNext = (long)ReadU32BE(data, pos);
            pos += 4;
            var blockEnd = (int)Math.Min(pos + distToNext, data.Length);
            var startX = ReadS32BE(data, pos) / 100.0 + centerX;
            pos += 4;
            var startY = -ReadS32BE(data, pos) / 100.0 + centerY;
            pos += 4;
            var absX = startX;
            var absY = startY;
            if (startX != 0 && startY != 0)
                stitches.Push(absX, absY, EmbroideryCommand.Jump);
            var (thread, next) = ReadThread(data, pos);
            threads.Add(thread);
            pos = next + 15 + 3;
            var si = pos;
            var justTrimmed = false;
            while (si < blockEnd - 1)
            {
                var rawX = data[si];
                var rawY = data[si + 1];
                si += 2;
                if (rawX != 0x80)
                {
                    absX += (sbyte)rawX;
                    absY += (sbyte)rawY;
                    stitches.Push(absX, absY, justTrimmed ? EmbroideryCommand.Jump : EmbroideryCommand.Stitch);
                    justTrimmed = false;
                    continue;
                }
                if (rawY == 0x01)
                {
                    if (si + 5 >= blockEnd)
                        throw new InvalidDataException("VP3: truncated long stitch record.");
                    absX += ReadS16BE(data, si);
                    absY += ReadS16BE(data, si + 2);
                    si += 6;

                    // Escape 0x80 0x03 sets trim state so the next move reads as a jump.
                    stitches.Push(absX, absY, justTrimmed ? EmbroideryCommand.Jump : EmbroideryCommand.Stitch);
                    justTrimmed = false;
                }
                else if (rawY == 0x03)
                {
                    stitches.Push(absX, absY, EmbroideryCommand.Trim);
                    justTrimmed = true;
                }
            }
            pos = blockEnd;
            if (i + 1 < colorCount)
            {
                var lastX = stitches.Count > 0 ? stitches.Data[(stitches.Count - 1) * StitchStride] : 0;
                var lastY = stitches.Count > 0 ? stitches.Data[(stitches.Count - 1) * StitchStride + 1] : 0;
                stitches.Push(lastX, lastY, EmbroideryCommand.ColorChange);
            }
        }
        if (stitches.Count > 0)
        {
            var last = stitches.Count - 1;
            stitches.Push(stitches.Data[last * StitchStride], stitches.Data[last * StitchStride + 1], EmbroideryCommand.End);
        }
        return new EmbroideryPattern(stitches.ToArray(), stitches.Count, threads, metadata);
    }

    public static byte[] Write(EmbroideryPattern pattern, string? variant = null)
    {
        var buf = new EmbroideryByteWriter(32768);
        var blocks = GetColorBlocks(pattern);
        buf.WriteString("%vsm%");
        buf.WriteU8(0x00);
        WriteString16(buf, "Produced by     Software Ltd");
        buf.WriteBytes([0x00, 0x02, 0x00]);
        var fileLen = buf.Position;
        buf.WriteU32BE(0);
        WriteString16(buf, "");
        var bounds = pattern.Bounds;
        buf.WriteS32BE(Trunc(bounds.MaxX * 100));
        buf.WriteS32BE(Trunc(-bounds.MinY * 100));
        buf.WriteS32BE(Trunc(bounds.MinX * 100));
        buf.WriteS32BE(Trunc(-bounds.MaxY * 100));
        var total = 0;
        for (var i = 0; i < pattern.StitchCount; i++)
            if ((EmbroideryCommand)pattern.Stitches[i * StitchStride + 2] != EmbroideryCommand.End)
                total++;
        buf.WriteS32BE(total);
        buf.WriteBytes([0x00, (byte)blocks.Count, 0x0c, 0x00, 0x01]);
        WriteDesignBlock(buf, blocks, bounds);
        buf.PatchDistanceBE(fileLen);
        return buf.ToArray();
    }

    // Scaled coordinates use 1/100 mm units and truncate rather than round.
    private static int Trunc(double value) => (int)Math.Truncate(value);

    private static int SkipString(byte[] data, int pos)
    {
        var len = ReadU16BE(data, pos);
        pos += 2;
        if (len > data.Length - pos)
            throw new InvalidDataException("VP3: string length out of bounds.");
        return pos + len;
    }

    private static (string Value, int Next) ReadString16(byte[] data, int pos)
    {
        var len = ReadU16BE(data, pos);
        pos += 2;
        if (len > data.Length - pos)
            throw new InvalidDataException("VP3: string length out of bounds.");
        var value = Encoding.UTF8.GetString(data, pos, len);
        return (value, pos + len);
    }

    private static (EmbroideryThread Thread, int Next) ReadThread(byte[] data, int pos)
    {
        var numColors = ReadU8(data, pos++);
        pos++;
        var color = "#000000";
        for (var m = 0; m < numColors; m++)
        {
            var rgb = ReadU24BE(data, pos);
            color = RgbToHex((rgb >> 16) & 0xff, (rgb >> 8) & 0xff, rgb & 0xff);
            pos += 3 + 1 + 2;
        }
        pos += 2;
        var catalog = ReadString16(data, pos);
        pos = catalog.Next;
        var desc = ReadString16(data, pos);
        pos = desc.Next;
        var brand = ReadString16(data, pos);
        pos = brand.Next;
        return (new EmbroideryThread(color, desc.Value.Length > 0 ? desc.Value : null,
            catalog.Value.Length > 0 ? catalog.Value : null, brand.Value.Length > 0 ? brand.Value : null), pos);
    }

    // VP3 strings store UTF-16BE width in a U16BE byte count.
    private static void WriteString16(EmbroideryByteWriter buf, string s)
    {
        buf.WriteU16BE(s.Length * 2);
        foreach (var c in s)
            buf.WriteBytes([0x00, (byte)c]);
    }

    private static void WriteString8(EmbroideryByteWriter buf, string s)
    {
        buf.WriteU16BE(s.Length);
        buf.WriteString(s);
    }

    private static void WriteThread(EmbroideryByteWriter buf, EmbroideryThread thread)
    {
        buf.WriteBytes([0x01, 0x00]);
        var (r, g, b) = EmbroideryWriterHelpers.ThreadToRgb(thread);
        buf.WriteU24BE((r << 16) | (g << 8) | b);
        buf.WriteBytes([0x00, 0x00, 0x00, 0x05, 0x28]);
        WriteString8(buf, thread.Catalog ?? "");
        WriteString8(buf, thread.Name ?? thread.Color);
        WriteString8(buf, thread.Brand ?? "");
    }

    private static List<ColorBlock> GetColorBlocks(EmbroideryPattern pattern)
    {
        var blocks = new List<ColorBlock>();
        var threadIndex = 0;
        var currentThread = pattern.Threads.Count > 0 ? pattern.Threads[0] : new EmbroideryThread("#000000", "Black");
        var current = new List<(double X, double Y, EmbroideryCommand Command)>();
        for (var i = 0; i < pattern.StitchCount; i++)
        {
            var idx = i * StitchStride;
            var x = pattern.Stitches[idx];
            var y = pattern.Stitches[idx + 1];
            var command = (EmbroideryCommand)pattern.Stitches[idx + 2];
            if (command is EmbroideryCommand.ColorChange or EmbroideryCommand.Stop)
            {
                blocks.Add(new ColorBlock(current, currentThread));
                current = [(x, y, command)];
                if (command == EmbroideryCommand.ColorChange)
                {
                    threadIndex++;
                    currentThread = threadIndex < pattern.Threads.Count ? pattern.Threads[threadIndex] : new EmbroideryThread("#000000", "Black");
                }
            }
            else
            {
                current.Add((x, y, command));
            }
        }
        blocks.Add(new ColorBlock(current, currentThread));
        return blocks;
    }

    // Signed byte deltas stay short; 0x80 0x01 escapes carry long moves.
    private static void WriteStitchBlock(
        EmbroideryByteWriter buf,
        List<(double X, double Y, EmbroideryCommand Command)> stitches,
        double startX,
        double startY)
    {
        buf.WriteBytes([0x00, 0x01, 0x00]);
        var len = buf.Position;
        buf.WriteU32BE(0);
        buf.WriteBytes([0x0a, 0xf6, 0x00]);
        double lastX = startX, lastY = startY;
        var trimmed = false;
        foreach (var (x, y, command) in stitches)
        {
            if (command == EmbroideryCommand.End)
            {
                buf.WriteBytes([0x80, 0x03]);
                break;
            }
            if (command == EmbroideryCommand.Trim)
            {
                buf.WriteBytes([0x80, 0x03]);
                trimmed = true;
                continue;
            }
            if (command == EmbroideryCommand.Jump)
            {
                if (!trimmed)
                {
                    buf.WriteBytes([0x80, 0x03]);
                    trimmed = true;
                }
                var dx = RoundInt(x - lastX);
                var dy = RoundInt(y - lastY);
                if (dx == 0 && dy == 0)
                    continue;
                lastX += dx;
                lastY += dy;
                WriteDelta(buf, dx, dy);
                continue;
            }
            if (command != EmbroideryCommand.Stitch)
                continue;
            trimmed = false;
            var sx = RoundInt(x - lastX);
            var sy = RoundInt(y - lastY);
            lastX += sx;
            lastY += sy;
            WriteDelta(buf, sx, sy);
        }
        buf.PatchDistanceBE(len);
    }

    // Long deltas use 0x80 0x01, U16BE x, U16BE y and 0x80 0x02.
    private static void WriteDelta(EmbroideryByteWriter buf, int dx, int dy)
    {
        if (dx is >= -127 and <= 127 && dy is >= -127 and <= 127)
        {
            buf.WriteU8(dx < 0 ? dx + 256 : dx);
            buf.WriteU8(dy < 0 ? dy + 256 : dy);
            return;
        }
        buf.WriteBytes([0x80, 0x01]);
        buf.WriteU16BE(dx < 0 ? dx + 0x10000 : dx);
        buf.WriteU16BE(dy < 0 ? dy + 0x10000 : dy);
        buf.WriteBytes([0x80, 0x02]);
    }

    private static void WriteColorBlock(
        EmbroideryByteWriter buf,
        ColorBlock block,
        bool isFirst,
        double centerX,
        double centerY)
    {
        buf.WriteBytes([0x00, 0x05, 0x00]);
        var len = buf.Position;
        buf.WriteU32BE(0);
        double firstX = 0, firstY = 0, lastX = 0, lastY = 0;
        if (block.Stitches.Count > 0)
        {
            if (!isFirst)
            {
                firstX = block.Stitches[0].X;
                firstY = block.Stitches[0].Y;
            }
            var last = block.Stitches[^1];
            lastX = last.X;
            lastY = last.Y;
        }
        buf.WriteS32BE(Trunc(firstX - centerX) * 100);
        buf.WriteS32BE(Trunc(-(firstY - centerY)) * 100);
        WriteThread(buf, block.Thread);
        buf.WriteS32BE(Trunc(lastX - firstX) * 100);
        buf.WriteS32BE(Trunc(-(lastY - firstY)) * 100);
        WriteStitchBlock(buf, block.Stitches, firstX, firstY);
        buf.WriteU8(0x00);
        buf.PatchDistanceBE(len);
    }

    // Design block records the hoop centre and extents relative to it.
    private static void WriteDesignBlock(EmbroideryByteWriter buf, List<ColorBlock> blocks, EmbroideryBounds bounds)
    {
        buf.WriteBytes([0x00, 0x03, 0x00]);
        var len = buf.Position;
        buf.WriteU32BE(0);
        var width = bounds.MaxX - bounds.MinX;
        var height = bounds.MaxY - bounds.MinY;
        var halfWidth = width / 2;
        var halfHeight = height / 2;
        var centerX = bounds.MaxX - halfWidth;
        var centerY = bounds.MaxY - halfHeight;
        buf.WriteS32BE(Trunc(centerX) * 100);
        buf.WriteS32BE(Trunc(-centerY) * 100);
        buf.WriteBytes([0x00, 0x00, 0x00]);
        buf.WriteS32BE(Trunc(halfWidth) * -100);
        buf.WriteS32BE(Trunc(halfWidth) * 100);
        buf.WriteS32BE(Trunc(halfHeight) * -100);
        buf.WriteS32BE(Trunc(halfHeight) * 100);
        buf.WriteS32BE(Trunc(width) * 100);
        buf.WriteS32BE(Trunc(height) * 100);
        WriteString16(buf, "");
        buf.WriteBytes([0x64, 0x64]);
        buf.WriteU32BE(4096);
        buf.WriteU32BE(0);
        buf.WriteU32BE(0);
        buf.WriteU32BE(4096);
        buf.WriteBytes([0x78, 0x78, 0x50, 0x50, 0x01, 0x00]);
        WriteString16(buf, "Produced by     Software Ltd");
        buf.WriteU16BE(blocks.Count);
        var isFirst = true;
        foreach (var block in blocks)
        {
            WriteColorBlock(buf, block, isFirst, centerX, centerY);
            isFirst = false;
        }
        buf.PatchDistanceBE(len);
    }

    // Leaf block length is closed here; Write patches the outer file block length.
}
