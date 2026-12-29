// Reads and writes Singer XXX embroidery files.

using static Filee.Engines.Embroidery.EmbroideryHelpers;

namespace Filee.Engines.Embroidery.Formats;

/// <summary>XXX stores a fixed header, signed two-byte stitches and a trailing RGB colour table.</summary>
internal static class XxxFormat
{
    private const int StitchOffset = 0x100;
    private const int MaxSmallDelta = 124;
    private const int MaxColors = 21;

    public static EmbroideryPattern Read(byte[] data)
    {
        if (data.Length < StitchOffset + 6)
            throw new InvalidDataException("XXX file too short.");
        var numColors = ReadU16LE(data, 0x27);
        if (numColors > 256)
            throw new InvalidDataException("XXX: invalid colour count.");
        var metadata = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        var threads = new List<EmbroideryThread>();
        var stitches = new EmbroideryStitchBuffer(50000);
        var endPos = ParseStitches(data, stitches);

        // The colour table follows the END marker as 0x00RRGGBB big-endian words.
        var colorPos = endPos + 2;
        if (numColors > 0 && (long)numColors * 4 > data.Length - colorPos)
            throw new InvalidDataException("XXX: colour table truncated.");
        for (var i = 0; i < numColors; i++)
        {
            var raw = ReadU32BE(data, colorPos);
            colorPos += 4;
            threads.Add(new EmbroideryThread(RgbToHex((int)(raw >> 16) & 0xff, (int)(raw >> 8) & 0xff, (int)raw & 0xff)));
        }
        return new EmbroideryPattern(stitches.ToArray(), stitches.Count, threads, metadata);
    }

    public static byte[] Write(EmbroideryPattern pattern, string? variant = null)
    {
        var nonEndCount = 0;
        var lastX = 0;
        var lastY = 0;
        for (var i = 0; i < pattern.StitchCount; i++)
        {
            var idx = i * StitchStride;
            var command = (EmbroideryCommand)pattern.Stitches[idx + 2];
            if (command == EmbroideryCommand.End)
                break;
            nonEndCount++;
            lastX = RoundInt(pattern.Stitches[idx]);
            lastY = RoundInt(pattern.Stitches[idx + 1]);
        }
        var bounds = pattern.Bounds;
        var width = Math.Max(0, RoundInt(bounds.MaxX - bounds.MinX));
        var height = Math.Max(0, RoundInt(bounds.MaxY - bounds.MinY));
        var minX = RoundInt(bounds.MinX);
        var maxY = RoundInt(bounds.MaxY);

        var buf = new EmbroideryByteWriter(65536);
        buf.WritePadding(0x17);
        buf.WriteU32LE(nonEndCount);
        buf.WritePadding(0x0c);
        var numColors = Math.Min(pattern.Threads.Count, MaxColors);
        buf.WriteU32LE(numColors);
        buf.WriteU16LE(0);
        buf.WriteU16LE(width);
        buf.WriteU16LE(height);
        buf.WriteU16LE(lastX);
        buf.WriteU16LE(-lastY);
        buf.WriteU16LE(-minX);
        buf.WriteU16LE(maxY);
        buf.WritePadding(0x42);
        buf.WriteU16LE(0);
        buf.WriteU16LE(0);
        buf.WritePadding(0x73);
        buf.WriteU16LE(0x0020);
        buf.WritePadding(0x08);
        var endOfStitchesOffset = buf.Position;
        buf.WriteU32LE(0);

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

                // Colour changes and stops emit a 0x7F 0x08 control record.
                case EmbroideryCommand.ColorChange:
                case EmbroideryCommand.Stop:
                    WriteJumpSplit(buf, dx, dy, 0x08);
                    xx = x;
                    yy = y;
                    break;
                case EmbroideryCommand.End:
                    return Finalize(buf, endOfStitchesOffset, pattern.Threads);
                case EmbroideryCommand.Stitch:
                    var remX = dx;
                    var remY = dy;
                    while (Math.Abs(remX) > MaxSmallDelta || Math.Abs(remY) > MaxSmallDelta)
                    {
                        var px = Math.Clamp(remX, -MaxSmallDelta, MaxSmallDelta);
                        var py = Math.Clamp(remY, -MaxSmallDelta, MaxSmallDelta);
                        buf.WriteS8(px);
                        buf.WriteS8(-py);
                        remX -= px;
                        remY -= py;
                    }
                    buf.WriteS8(remX);
                    buf.WriteS8(-remY);
                    xx = x;
                    yy = y;
                    break;
                case EmbroideryCommand.Trim:
                    buf.WriteBytes([0x7f, 0x03, 0x00, 0x00]);
                    break;
                case EmbroideryCommand.Jump:
                case EmbroideryCommand.SequinEject:
                    if (command != EmbroideryCommand.Jump || dx != 0 || dy != 0)
                        WriteJumpSplit(buf, dx, dy, 0x01);
                    xx = x;
                    yy = y;
                    break;
                case EmbroideryCommand.SequinMode:
                    break;
            }
        }
        return Finalize(buf, endOfStitchesOffset, pattern.Threads);
    }

    // Long jumps split into 0x7F 0x01 chunks capped at 124 units.
    private static void WriteJumpSplit(EmbroideryByteWriter buf, int dx, int dy, int control)
    {
        while (Math.Abs(dx) > MaxSmallDelta || Math.Abs(dy) > MaxSmallDelta)
        {
            var px = Math.Clamp(dx, -MaxSmallDelta, MaxSmallDelta);
            var py = Math.Clamp(dy, -MaxSmallDelta, MaxSmallDelta);
            buf.WriteBytes([0x7f, 0x01]);
            buf.WriteS8(px);
            buf.WriteS8(-py);
            dx -= px;
            dy -= py;
        }
        buf.WriteBytes([0x7f, (byte)control]);
        buf.WriteS8(dx);
        buf.WriteS8(-dy);
    }

    // End-of-stitches offset is patched before the END marker and colour table.
    private static byte[] Finalize(EmbroideryByteWriter buf, int endOffset, List<EmbroideryThread> threads)
    {
        buf.PatchU32LE(endOffset, buf.Position);
        buf.WriteBytes([0x7f, 0x7f, 0x02, 0x14, 0x00, 0x00]);
        var count = Math.Min(threads.Count, MaxColors);
        for (var i = 0; i < count; i++)
        {
            var (r, g, b) = EmbroideryWriterHelpers.ThreadToRgb(threads[i]);
            buf.WriteBytes([0x00, (byte)r, (byte)g, (byte)b]);
        }
        for (var i = count; i < MaxColors; i++)
            buf.WriteU32LE(0);
        buf.WriteU32LE(0xffffff00);
        buf.WriteBytes([0x00, 0x01]);
        return buf.ToArray();
    }

    private static int ParseStitches(byte[] data, EmbroideryStitchBuffer stitches)
    {
        var pos = StitchOffset;
        int absX = 0, absY = 0;
        while (pos < data.Length)
        {
            var b1 = ReadU8(data, pos++);
            if (b1 is 0x7d or 0x7e)
            {
                if (pos + 3 >= data.Length)
                    throw new InvalidDataException("XXX: truncated jump record.");
                var x = ReadS16LE(data, pos);
                pos += 2;
                var y = ReadS16LE(data, pos);
                pos += 2;
                absX += x;
                absY -= y;
                stitches.Push(absX, absY, EmbroideryCommand.Jump);
                continue;
            }
            if (pos >= data.Length)
                throw new InvalidDataException("XXX: truncated stitch record.");
            var b2 = ReadU8(data, pos++);
            if (b1 != 0x7f)
            {
                var dx = (sbyte)data[pos - 2];
                var dy = (sbyte)data[pos - 1];
                absX += dx;
                absY -= dy;
                stitches.Push(absX, absY, EmbroideryCommand.Stitch);
                continue;
            }
            if (pos + 1 >= data.Length)
                throw new InvalidDataException("XXX: truncated control record.");
            var b3 = ReadU8(data, pos++);
            var b4 = ReadU8(data, pos++);
            var sx = b3 > 127 ? b3 - 256 : b3;
            var sy = b4 > 127 ? b4 - 256 : b4;

            // 0x7F control codes distinguish jumps, trims, colour changes and end.
            if (b2 == 0x01)
            {
                absX += sx;
                absY -= sy;
                stitches.Push(absX, absY, EmbroideryCommand.Jump);
            }
            else if (b2 == 0x03)
            {
                stitches.Push(absX, absY, EmbroideryCommand.Trim);
                if (sx != 0 || sy != 0)
                {
                    absX += sx;
                    absY -= sy;
                    stitches.Push(absX, absY, EmbroideryCommand.Jump);
                }
            }
            else if (b2 == 0x08 || b2 is >= 0x0a and <= 0x17)
            {
                absX += sx;
                absY -= sy;
                stitches.Push(absX, absY, EmbroideryCommand.ColorChange);
            }
            else if (b2 is 0x7f or 0x18)
            {
                if ((b2 == 0x7f && b3 != 0x02) || (b2 == 0x18 && (b3 != 0 || b4 != 0)))
                    throw new InvalidDataException("XXX: invalid end marker.");
                stitches.Push(absX, absY, EmbroideryCommand.End);
                return pos;
            }
            else
            {
                throw new InvalidDataException("XXX: unknown control record.");
            }
        }
        throw new InvalidDataException("XXX: end record is missing.");
    }
}
