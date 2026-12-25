// Reads and writes Pfaff / Viking VIP embroidery files.

using static Filee.Engines.Embroidery.EmbroideryHelpers;

namespace Filee.Engines.Embroidery.Formats;

/// <summary>VIP stores XOR-chained colour records and three LZ/Huffman stitch streams.</summary>
internal static class VipFormat
{
    private const int MaxDelta = 127;
    private const int MaxColors = 24;

    private static readonly byte[] DecodeTable =
    [
        0x2e, 0x82, 0xe4, 0x6f, 0x38, 0xa9, 0xdc, 0xc6, 0x7b, 0xb6, 0x28, 0xac, 0xfd,
        0xaa, 0x8a, 0x4e, 0x76, 0x2e, 0xf0, 0xe4, 0x25, 0x1b, 0x8a, 0x68, 0x4e, 0x92,
        0xb9, 0xb4, 0x95, 0xf0, 0x3e, 0xef, 0xf7, 0x40, 0x24, 0x18, 0x39, 0x31, 0xbb,
        0xe1, 0x53, 0xa8, 0x1f, 0xb1, 0x3a, 0x07, 0xfb, 0xcb, 0xe6, 0x00, 0x81, 0x50,
        0x0e, 0x40, 0xe1, 0x2c, 0x73, 0x50, 0x0d, 0x91, 0xd6, 0x0a, 0x5d, 0xd6, 0x8b,
        0xb8, 0x62, 0xae, 0x47, 0x00, 0x53, 0x5a, 0xb7, 0x80, 0xaa, 0x28, 0xf7, 0x5d,
        0x70, 0x5e, 0x2c, 0x0b, 0x98, 0xe3, 0xa0, 0x98, 0x60, 0x47, 0x89, 0x9b, 0x82,
        0xfb, 0x40, 0xc9, 0xb4, 0x00, 0x0e, 0x68, 0x6a, 0x1e, 0x09, 0x85, 0xc0, 0x53,
        0x81, 0xd1, 0x98, 0x89, 0xaf, 0xe8, 0x85, 0x4f, 0xe3, 0x69, 0x89, 0x03, 0xa1,
        0x2e, 0x8f, 0xcf, 0xed, 0x91, 0x9f, 0x58, 0x1e, 0xd6, 0x84, 0x3c, 0x09, 0x27,
        0xbd, 0xf4, 0xc3, 0x90, 0xc0, 0x51, 0x1b, 0x2b, 0x63, 0xbc, 0xb9, 0x3d, 0x40,
        0x4d, 0x62, 0x6f, 0xe0, 0x8c, 0xf5, 0x5d, 0x08, 0xfd, 0x3d, 0x50, 0x36, 0xd7,
        0xc9, 0xc9, 0x43, 0xe4, 0x2d, 0xcb, 0x95, 0xb6, 0xf4, 0x0d, 0xea, 0xc2, 0xfd,
        0x66, 0x3f, 0x5e, 0xbd, 0x69, 0x06, 0x2a, 0x03, 0x19, 0x47, 0x2b, 0xdf, 0x38,
        0xea, 0x4f, 0x80, 0x49, 0x95, 0xb2, 0xd6, 0xf9, 0x9a, 0x75, 0xf4, 0xd8, 0x9b,
        0x1d, 0xb0, 0xa4, 0x69, 0xdb, 0xa9, 0x21, 0x79, 0x6f, 0xd8, 0xde, 0x33, 0xfe,
        0x9f, 0x04, 0xe5, 0x9a, 0x6b, 0x9b, 0x73, 0x83, 0x62, 0x7c, 0xb9, 0x66, 0x76,
        0xf2, 0x5b, 0xc9, 0x5e, 0xfc, 0x74, 0xaa, 0x6c, 0xf1, 0xcd, 0x93, 0xce, 0xe9,
        0x80, 0x53, 0x03, 0x3b, 0x97, 0x4b, 0x39, 0x76, 0xc2, 0xc1, 0x56, 0xcb, 0x70,
        0xfd, 0x3b, 0x3e, 0x52, 0x57, 0x81, 0x5d, 0x56, 0x8d, 0x51, 0x90, 0xd4, 0x76,
        0xd7, 0xd5, 0x16, 0x02, 0x6d, 0xf2, 0x4d, 0xe1, 0x0e, 0x96, 0x4f, 0xa1, 0x3a,
        0xa0, 0x60, 0x59, 0x64, 0x04, 0x1a, 0xe4, 0x67, 0xb6, 0xed, 0x3f, 0x74, 0x20,
        0x55, 0x1f, 0xfb, 0x23, 0x92, 0x91, 0x53, 0xc8, 0x65, 0xab, 0x9d, 0x51, 0xd6,
        0x73, 0xde, 0x01, 0xb1, 0x80, 0xb7, 0xc0, 0xd6, 0x80, 0x1c, 0x2e, 0x3c, 0x83,
        0x63, 0xee, 0xbc, 0x33, 0x25, 0xe2, 0x0e, 0x7a, 0x67, 0xde, 0x3f, 0x71, 0x14,
        0x49, 0x9c, 0x92, 0x93, 0x0d, 0x26, 0x9a, 0x0e, 0xda, 0xed, 0x6f, 0xa4, 0x89,
        0x0c, 0x1b, 0xf0, 0xa1, 0xdf, 0xe1, 0x9e, 0x3c, 0x04, 0x78, 0xe4, 0xab, 0x6d,
        0xff, 0x9c, 0xaf, 0xca, 0xc7, 0x88, 0x17, 0x9c, 0xe5, 0xb7, 0x33, 0x6d, 0xdc,
        0xed, 0x8f, 0x6c, 0x18, 0x1d, 0x71, 0x06, 0xb1, 0xc5, 0xe2, 0xcf, 0x13, 0x77,
        0x81, 0xc5, 0xb7, 0x0a, 0x14, 0x0a, 0x6b, 0x40, 0x26, 0xa0, 0x88, 0xd1, 0x62,
        0x6a, 0xb3, 0x50, 0x12, 0xb9, 0x9b, 0xb5, 0x83, 0x9b, 0x37,
    ];

    public static EmbroideryPattern Read(byte[] data)
    {
        if (data.Length < 46)
            throw new InvalidDataException("VIP file too short.");
        if (ReadU32LE(data, 0) != 0x0190fc5d)
            throw new InvalidDataException("Invalid VIP header.");
        var stitchCount = CheckedCount(ReadU32LE(data, 4), 2_000_000);
        var colorCount = CheckedCount(ReadU32LE(data, 8), 256);
        var attrOffset = CheckedOffset(ReadU32LE(data, 20), data.Length);
        var xOffset = CheckedOffset(ReadU32LE(data, 24), data.Length);
        var yOffset = CheckedOffset(ReadU32LE(data, 28), data.Length);
        var metadata = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
        {
            ["name"] = ReadString(data, 32, 8).Trim(),
        };
        if (stitchCount <= 0 || attrOffset < 46 || xOffset < attrOffset || yOffset < xOffset || yOffset > data.Length)
            throw new InvalidDataException("Corrupt VIP stream offsets.");

        // Four-byte XOR-chained colour records start right after the 46-byte header.
        var threads = new List<EmbroideryThread>();
        var pos = 46;
        byte previous = 0;
        for (var i = 0; i < colorCount; i++)
        {
            if (pos + 4 > data.Length)
                break;
            var rgb = new int[3];
            for (var c = 0; c < 3; c++)
            {
                var encoded = data[pos++];
                rgb[c] = encoded ^ DecodeTable[(i * 4 + c) % DecodeTable.Length] ^ previous;
                previous = encoded;
            }
            pos++;
            previous = data[pos - 1];
            threads.Add(new EmbroideryThread(RgbToHex(rgb[0], rgb[1], rgb[2]), $"Thread {i + 1}"));
        }
        var attributes = EmbroideryLzHuffman.Expand(data[attrOffset..xOffset], stitchCount);
        var xs = EmbroideryLzHuffman.Expand(data[xOffset..yOffset], stitchCount);
        var ys = EmbroideryLzHuffman.Expand(data[yOffset..], stitchCount);
        var count = Math.Min(Math.Min(attributes.Count, xs.Count), ys.Count);
        var stitches = new EmbroideryStitchBuffer(Math.Max(1024, count + 8));
        int x = 0, y = 0;
        for (var i = 0; i < count; i++)
        {
            var cmd = attributes[i];
            var dx = (sbyte)xs[i];
            var dy = -(sbyte)ys[i];
            if (cmd == 0x90)
            {
                if (dx != 0 || dy != 0)
                {
                    x += dx;
                    y += dy;
                    stitches.Push(x, y, EmbroideryCommand.Stitch);
                }
                break;
            }
            if (cmd == 0x84)
            {
                stitches.Push(x, y, EmbroideryCommand.ColorChange);
                continue;
            }
            x += dx;
            y += dy;
            stitches.Push(x, y, cmd == 0x81 ? EmbroideryCommand.Jump : EmbroideryCommand.Stitch);
        }
        stitches.Push(x, y, EmbroideryCommand.End);
        return new EmbroideryPattern(stitches.ToArray(), stitches.Count, threads, metadata);
    }

    // Three LZ/Huffman streams encode attributes, X deltas and Y deltas.
    public static byte[] Write(EmbroideryPattern pattern, string? variant = null)
    {
        var colorCount = Math.Clamp(pattern.Threads.Count > 0 ? pattern.Threads.Count : 1, 1, MaxColors);
        var attrs = new List<byte>();
        var xs = new List<byte>();
        var ys = new List<byte>();
        int px = 0, py = 0;
        void PushMove(int dx, int dy, byte attr)
        {
            attrs.Add(attr);
            xs.Add((byte)(dx & 0xff));
            ys.Add((byte)(-dy & 0xff));
        }
        for (var i = 0; i < pattern.StitchCount; i++)
        {
            var idx = i * StitchStride;
            var x = RoundInt(pattern.Stitches[idx]);
            var y = RoundInt(pattern.Stitches[idx + 1]);
            var command = (EmbroideryCommand)pattern.Stitches[idx + 2];
            var dx = x - px;
            var dy = y - py;
            if (command is EmbroideryCommand.Stitch or EmbroideryCommand.Jump)
            {
                var attr = command == EmbroideryCommand.Stitch ? (byte)0x80 : (byte)0x81;
                while (Math.Abs(dx) > MaxDelta || Math.Abs(dy) > MaxDelta)
                {
                    var sx = Math.Clamp(dx, -MaxDelta, MaxDelta);
                    var sy = Math.Clamp(dy, -MaxDelta, MaxDelta);
                    PushMove(sx, sy, attr);
                    dx -= sx;
                    dy -= sy;
                }
                PushMove(dx, dy, attr);
                px = x;
                py = y;
            }
            else if (command is EmbroideryCommand.ColorChange or EmbroideryCommand.Stop)
            {
                PushMove(0, 0, 0x84);
            }
            else if (command == EmbroideryCommand.Trim)
            {
                PushMove(0, 0, 0x81);
            }
            else if (command == EmbroideryCommand.End)
            {
                PushMove(0, 0, 0x90);
                break;
            }
        }
        if (attrs.Count == 0 || attrs[^1] != 0x90)
            PushMove(0, 0, 0x90);

        var attrEncoded = EmbroideryLzHuffman.EncodeLiteralStream(attrs.ToArray());
        var xEncoded = EmbroideryLzHuffman.EncodeLiteralStream(xs.ToArray());
        var yEncoded = EmbroideryLzHuffman.EncodeLiteralStream(ys.ToArray());
        var commentOffset = 46 + colorCount * 8;
        var attrOffset = commentOffset + 6;
        var xOffset = attrOffset + attrEncoded.Length;
        var yOffset = xOffset + xEncoded.Length;
        var bounds = pattern.Bounds;

        var buf = new EmbroideryByteWriter(1024 + attrs.Count * 4);
        buf.WriteU32LE(0x0190fc5d);
        buf.WriteU32LE(attrs.Count);
        buf.WriteU32LE(colorCount);
        buf.WriteU16LE(RoundInt(bounds.MaxX) & 0xffff);
        buf.WriteU16LE(RoundInt(-bounds.MinY) & 0xffff);
        buf.WriteU16LE(RoundInt(bounds.MinX) & 0xffff);
        buf.WriteU16LE(RoundInt(-bounds.MaxY) & 0xffff);
        buf.WriteU32LE(attrOffset);
        buf.WriteU32LE(xOffset);
        buf.WriteU32LE(yOffset);
        var name = pattern.Name.Length > 8 ? pattern.Name[..8] : pattern.Name;
        buf.WriteStringPadded(name, 8, 0);
        buf.WriteU16LE(0);
        buf.WriteU32LE(commentOffset);

        // Colour records XOR against the fixed table and the previous encoded byte.
        byte previous = 0;
        for (var i = 0; i < colorCount; i++)
        {
            var thread = i < pattern.Threads.Count ? pattern.Threads[i] : new EmbroideryThread("#000000");
            var (r, g, b) = EmbroideryWriterHelpers.ThreadToRgb(thread);
            var record = new[] { r, g, b, 0 };
            for (var c = 0; c < 4; c++)
            {
                var encoded = record[c] ^ DecodeTable[i * 4 + c] ^ previous;
                buf.WriteU8(encoded);
                previous = (byte)encoded;
            }
        }
        for (var i = 0; i < colorCount; i++)
            buf.WriteU32LE(1);
        buf.WriteU32LE(1);
        buf.WriteU16LE(0);

        // Streams follow the header, colour block, order words and empty comment.
        buf.WriteBytes(attrEncoded);
        buf.WriteBytes(xEncoded);
        buf.WriteBytes(yEncoded);
        return buf.ToArray();
    }
}
