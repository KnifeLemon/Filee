// Reads and writes Husqvarna Viking HUS embroidery files.

using static Filee.Engines.Embroidery.EmbroideryHelpers;

namespace Filee.Engines.Embroidery.Formats;

/// <summary>HUS compresses command, X and Y streams separately with LZ/Huffman.</summary>
internal static class HusFormat
{
    private const int MaxDelta = 127;

    public static EmbroideryPattern Read(byte[] data)
    {
        if (data.Length < 36)
            throw new InvalidDataException("HUS file too short.");
        var stitchCount = CheckedCount(ReadU32LE(data, 4), 2_000_000);
        var colorCount = CheckedCount(ReadU32LE(data, 8), 256);
        var commandOffset = CheckedOffset(ReadU32LE(data, 20), data.Length);
        var xOffset = CheckedOffset(ReadU32LE(data, 24), data.Length);
        var yOffset = CheckedOffset(ReadU32LE(data, 28), data.Length);
        var metadata = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        var name = ReadString(data, 32, 8).Trim();
        if (name.Length > 0)
            metadata["name"] = name;
        var pos = 42;
        var threads = new List<EmbroideryThread>();
        for (var i = 0; i < colorCount; i++)
        {
            if (pos + 1 >= commandOffset || pos + 1 >= data.Length)
                break;
            var index = ReadU16LE(data, pos) % EmbroideryPalettes.Hus.Length;
            pos += 2;
            threads.Add(EmbroideryPalettes.Hus[index]);
        }
        if (commandOffset < 36 || commandOffset > xOffset || xOffset > yOffset || yOffset > data.Length)
            throw new InvalidDataException("Invalid HUS stream offsets.");

        // Three LZ/Huffman streams hold commands, X deltas and Y deltas.
        var cmdStream = EmbroideryLzHuffman.Expand(data[commandOffset..xOffset], stitchCount);
        var xStream = EmbroideryLzHuffman.Expand(data[xOffset..yOffset], stitchCount);
        var yStream = EmbroideryLzHuffman.Expand(data[yOffset..], stitchCount);
        var count = Math.Min(Math.Min(cmdStream.Count, xStream.Count), yStream.Count);
        var stitches = new EmbroideryStitchBuffer(Math.Max(1000, count + 8));
        double absX = 0, absY = 0;
        for (var i = 0; i < count; i++)
        {
            var cmd = cmdStream[i];
            var dx = (sbyte)xStream[i];
            var dy = -(sbyte)yStream[i];
            if (cmd == 0x90)
                break;
            var move = cmd switch
            {
                0x80 => EmbroideryCommand.Stitch,
                0x81 => EmbroideryCommand.Jump,
                0x84 => EmbroideryCommand.ColorChange,
                0x88 => EmbroideryCommand.Trim,
                _ => (EmbroideryCommand?)null,
            };
            if (move is null)
                break;
            if (move == EmbroideryCommand.Trim)
            {
                if (dx != 0 || dy != 0)
                {
                    absX += dx;
                    absY += dy;
                    stitches.Push(absX, absY, EmbroideryCommand.Jump);
                }
                stitches.Push(absX, absY, EmbroideryCommand.Trim);
                continue;
            }
            absX += dx;
            absY += dy;

            // 0x80 stitches, 0x81 jumps, 0x84 colour changes and 0x88 trims.
            stitches.Push(absX, absY, move.Value);
        }
        stitches.Push(absX, absY, EmbroideryCommand.End);
        return new EmbroideryPattern(stitches.ToArray(), stitches.Count, threads, metadata);
    }

    public static byte[] Write(EmbroideryPattern pattern, string? variant = null)
    {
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

        var cmdList = new List<byte>();
        var xList = new List<byte>();
        var yList = new List<byte>();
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
                case EmbroideryCommand.SequinMode:
                case EmbroideryCommand.SequinEject:
                    break;
                case EmbroideryCommand.Stitch:
                case EmbroideryCommand.Jump:
                case EmbroideryCommand.ColorChange:
                case EmbroideryCommand.Stop:
                    while (Math.Abs(dx) > MaxDelta || Math.Abs(dy) > MaxDelta)
                    {
                        var px = Math.Clamp(dx, -MaxDelta, MaxDelta);
                        var py = Math.Clamp(dy, -MaxDelta, MaxDelta);
                        cmdList.Add(0x81);
                        xList.Add((byte)(px & 0xff));
                        yList.Add((byte)(-py & 0xff));
                        dx -= px;
                        dy -= py;
                    }
                    var ctrl = command == EmbroideryCommand.Stitch ? 0x80
                        : command == EmbroideryCommand.Jump ? 0x81 : 0x84;
                    cmdList.Add((byte)ctrl);
                    xList.Add((byte)(dx & 0xff));
                    yList.Add((byte)(-dy & 0xff));
                    xx = x;
                    yy = y;
                    break;
                case EmbroideryCommand.Trim:
                    cmdList.Add(0x88);
                    xList.Add(0);
                    yList.Add(0);
                    break;

                // 0x90 ends the stream; 0x88 trims and 0x84 changes colour.
                case EmbroideryCommand.End:
                    cmdList.Add(0x90);
                    xList.Add(0);
                    yList.Add(0);
                    break;
            }
        }
        if (cmdList.Count == 0 || cmdList[^1] != 0x90)
        {
            cmdList.Add((byte)0x90);
            xList.Add(0);
            yList.Add(0);
        }

        var cmdEncoded = EmbroideryLzHuffman.EncodeLiteralStream(cmdList.ToArray());
        var xEncoded = EmbroideryLzHuffman.EncodeLiteralStream(xList.ToArray());

        // Each stream compresses independently before the header is assembled.
        var yEncoded = EmbroideryLzHuffman.EncodeLiteralStream(yList.ToArray());
        var commandOffset = 42 + colorCount * 2;
        var xOffset = commandOffset + cmdEncoded.Length;
        var yOffset = xOffset + xEncoded.Length;
        var bounds = pattern.Bounds;

        var buf = new EmbroideryByteWriter();
        buf.WriteBytes([0x5d, 0xfc, 0xc8, 0x00]);
        buf.WriteU32LE(cmdList.Count);
        buf.WriteU32LE(colorCount);
        buf.WriteU16LE(Math.Max(0, RoundInt(bounds.MaxX)) & 0xffff);
        buf.WriteU16LE(Math.Max(0, RoundInt(-bounds.MinY)) & 0xffff);
        buf.WriteU16LE(Math.Max(0, RoundInt(-bounds.MinX)) & 0xffff);
        buf.WriteU16LE(Math.Max(0, RoundInt(bounds.MaxY)) & 0xffff);
        buf.WriteU32LE(commandOffset);
        buf.WriteU32LE(xOffset);
        buf.WriteU32LE(yOffset);
        var name = pattern.Name.Length > 8 ? pattern.Name[..8] : pattern.Name;
        buf.WriteStringPadded(name, 8, 0);
        buf.WriteU16LE(0);
        for (var i = 0; i < colorCount; i++)
        {
            var thread = i < pattern.Threads.Count ? pattern.Threads[i] : new EmbroideryThread("#000000", "Black");
            buf.WriteU16LE(EmbroideryWriterHelpers.NearestPaletteIndex(thread, EmbroideryPalettes.Hus));
        }
        buf.WriteBytes(cmdEncoded);
        buf.WriteBytes(xEncoded);
        buf.WriteBytes(yEncoded);
        return buf.ToArray();
    }
}
