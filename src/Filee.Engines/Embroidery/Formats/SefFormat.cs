// Reads and writes Wings Systems SEF embroidery files.

using static Filee.Engines.Embroidery.EmbroideryHelpers;

namespace Filee.Engines.Embroidery.Formats;

/// <summary>SEF combines two-byte signed stitch tokens with 0x80 four-byte control tokens.</summary>
internal static class SefFormat
{
    private const int HeaderSize = 36;
    private const int PaletteEntries = 256;
    private const int SectionPrefix = 15;
    private const int MaxDelta = 127;
    private const int MaxThreads = 200;
    private const int CmdJump = 0x00;
    private const int CmdTrim = 0x10;
    private const int CmdEnd = 0x7f;

    public static EmbroideryPattern Read(byte[] data)
    {
        if (data.Length < HeaderSize || data[0] != 0x17)
            throw new InvalidDataException("Invalid SEF header.");
        var sectionOffset = ReadU16LE(data, 1);
        var threadCount = ReadU16LE(data, 33);
        var tokenStart = sectionOffset + SectionPrefix;
        if (threadCount > 256 || sectionOffset < HeaderSize + threadCount * 4 || tokenStart >= data.Length)
            throw new InvalidDataException("Corrupt SEF header.");
        var threads = new List<EmbroideryThread>();
        for (var i = 0; i < threadCount; i++)
        {
            var offset = HeaderSize + i * 4;
            threads.Add(new EmbroideryThread(RgbToHex(data[offset], data[offset + 1], data[offset + 2]), $"Thread {i + 1}"));
        }
        var stitches = new EmbroideryStitchBuffer(Math.Max(1024, (data.Length - tokenStart) / 2 + 8));
        var pos = tokenStart;
        int x = 0, y = 0;
        var ended = false;
        while (pos + 1 < data.Length)
        {
            if (data[pos] == 0x80)
            {
                if (pos + 3 >= data.Length)
                    throw new InvalidDataException("SEF: truncated control record.");
                var code = data[pos + 1];
                var dx = (sbyte)data[pos + 2];
                var dy = (sbyte)data[pos + 3];
                pos += 4;
                if (code == CmdEnd)
                {
                    ended = true;
                    break;
                }
                x += dx;
                y += dy;
                if (code == CmdJump)
                    stitches.Push(x, y, EmbroideryCommand.Jump);
                else if (code <= threadCount)
                {
                    if (stitches.Count > 0)
                        stitches.Push(x, y, EmbroideryCommand.ColorChange);
                }
                else
                {
                    stitches.Push(x, y, EmbroideryCommand.Trim);
                }
                continue;
            }
            x += (sbyte)data[pos];
            y += (sbyte)data[pos + 1];
            pos += 2;
            stitches.Push(x, y, EmbroideryCommand.Stitch);
        }
        if (!ended)
            throw new InvalidDataException("SEF: end record is missing.");
        stitches.Push(x, y, EmbroideryCommand.End);
        return new EmbroideryPattern(stitches.ToArray(), stitches.Count, threads);
    }

    // Header, thread colours and a fixed 256-entry palette precede the token stream.
    public static byte[] Write(EmbroideryPattern pattern, string? variant = null)
    {
        var colorChanges = 0;
        for (var i = 0; i < pattern.StitchCount; i++)
            if ((EmbroideryCommand)pattern.Stitches[i * StitchStride + 2] is EmbroideryCommand.ColorChange or EmbroideryCommand.Stop)
                colorChanges++;
        var threadCount = Math.Clamp(Math.Max(Math.Max(pattern.Threads.Count, colorChanges + 1), 1), 1, MaxThreads);
        var tokens = new EmbroideryByteWriter(1024 + pattern.StitchCount * 3);
        tokens.WriteBytes([0x80, 0x01, 0x00, 0x00]);
        int px = 0, py = 0, stitchTokens = 0, changes = 0;
        for (var i = 0; i < pattern.StitchCount; i++)
        {
            var idx = i * StitchStride;
            var x = RoundInt(pattern.Stitches[idx]);
            var y = RoundInt(pattern.Stitches[idx + 1]);
            var command = (EmbroideryCommand)pattern.Stitches[idx + 2];
            var dx = x - px;
            var dy = y - py;
            switch (command)
            {
                case EmbroideryCommand.Stitch:
                case EmbroideryCommand.SequinEject:
                    var cx = dx;
                    var cy = dy;
                    do
                    {
                        var sx = Math.Clamp(cx, -MaxDelta, MaxDelta);
                        var sy = Math.Clamp(cy, -MaxDelta, MaxDelta);
                        WriteStitch(tokens, sx, sy);
                        stitchTokens++;
                        cx -= sx;
                        cy -= sy;
                    } while (cx != 0 || cy != 0);
                    px = x;
                    py = y;
                    break;
                case EmbroideryCommand.Jump:
                    WriteJump(tokens, dx, dy);
                    px = x;
                    py = y;
                    break;
                case EmbroideryCommand.Trim:
                case EmbroideryCommand.Stop:
                    var tx = dx;
                    var ty = dy;
                    while (Math.Abs(tx) > MaxDelta || Math.Abs(ty) > MaxDelta)
                    {
                        var sx = Math.Clamp(tx, -MaxDelta, MaxDelta);
                        var sy = Math.Clamp(ty, -MaxDelta, MaxDelta);
                        WriteJump(tokens, sx, sy);
                        tx -= sx;
                        ty -= sy;
                    }
                    tokens.WriteBytes([0x80, CmdTrim, (byte)(tx < 0 ? tx + 256 : tx), (byte)(ty < 0 ? ty + 256 : ty)]);
                    px = x;
                    py = y;
                    break;

                // Colour-change commands use 1-based thread codes clamped to the palette.
                case EmbroideryCommand.ColorChange:
                    changes++;
                    var code = Math.Clamp(changes + 1, 1, threadCount);
                    var qx = dx;
                    var qy = dy;
                    while (Math.Abs(qx) > MaxDelta || Math.Abs(qy) > MaxDelta)
                    {
                        var sx = Math.Clamp(qx, -MaxDelta, MaxDelta);
                        var sy = Math.Clamp(qy, -MaxDelta, MaxDelta);
                        WriteJump(tokens, sx, sy);
                        qx -= sx;
                        qy -= sy;
                    }
                    tokens.WriteBytes([0x80, (byte)code, (byte)(qx < 0 ? qx + 256 : qx), (byte)(qy < 0 ? qy + 256 : qy)]);
                    px = x;
                    py = y;
                    break;
                case EmbroideryCommand.End:
                    i = pattern.StitchCount;
                    break;
                case EmbroideryCommand.SequinMode:
                    break;
            }
        }
        tokens.WriteBytes([0x80, CmdEnd, 0x00, 0x00]);

        // Section offset points past the colour table and 1024-byte palette.
        var body = tokens.ToArray();
        var colorsEnd = HeaderSize + threadCount * 4;
        var sectionOffset = colorsEnd + PaletteEntries * 4;
        var trailingPointer = sectionOffset - threadCount * 4 - 30;
        var bounds = pattern.Bounds;

        var output = new EmbroideryByteWriter(sectionOffset + SectionPrefix + body.Length + 16);
        output.WriteU8(0x17);
        output.WriteU16LE(sectionOffset);
        output.WriteU16LE(0);
        output.WriteU16LE(Math.Max(0, RoundInt(bounds.MaxX - bounds.MinX)));
        output.WriteU16LE(Math.Max(0, RoundInt(bounds.MaxY - bounds.MinY)));
        output.WriteU16LE(stitchTokens);
        output.WriteU16LE(0);
        output.WriteU16LE(colorChanges);
        output.WritePadding(16);
        output.WriteU16LE(Math.Clamp(trailingPointer, 0, 0xffff));
        output.WriteU16LE(threadCount);
        output.WriteU8(0);
        for (var i = 0; i < threadCount; i++)
        {
            var thread = i < pattern.Threads.Count ? pattern.Threads[i] : new EmbroideryThread("#000000");
            var (r, g, b) = EmbroideryWriterHelpers.ThreadToRgb(thread);
            output.WriteBytes([(byte)r, (byte)g, (byte)b, 0x00]);
        }
        for (var i = 0; i < PaletteEntries; i++)
            output.WriteBytes([0x00, (byte)(i * 29 & 0xff), (byte)(i * 13 & 0xff), (byte)(i * 7 & 0xff)]);
        output.WriteBytes([0x00, 0x80, 0x00, 0x00, 0x00, 0x18, 0x00, 0x00, 0x00, 0x00, 0xda]);
        output.WriteU16LE(body.Length);
        output.WriteU16LE(0);
        output.WriteBytes(body);
        return output.ToArray(); // Token stream follows the 15-byte section prefix.
    }

    private static void WriteStitch(EmbroideryByteWriter tokens, int dx, int dy)
    {
        tokens.WriteU8(dx < 0 ? dx + 256 : dx);
        tokens.WriteU8(dy < 0 ? dy + 256 : dy);
    }

    private static void WriteJump(EmbroideryByteWriter tokens, int dx, int dy)
    {
        var cx = dx;
        var cy = dy;
        do
        {
            var sx = Math.Clamp(cx, -MaxDelta, MaxDelta);

            // Oversized jumps split into 0x80 0x00 prefix records.
            var sy = Math.Clamp(cy, -MaxDelta, MaxDelta);
            tokens.WriteBytes([0x80, CmdJump]);
            WriteStitch(tokens, sx, sy);
            cx -= sx;
            cy -= sy;
        } while (cx != 0 || cy != 0);
    }
}
