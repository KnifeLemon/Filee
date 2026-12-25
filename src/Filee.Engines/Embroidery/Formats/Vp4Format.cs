// Reads and writes Husqvarna Viking / Pfaff VP4 embroidery containers.

using System.Text;
using static Filee.Engines.Embroidery.EmbroideryHelpers;

namespace Filee.Engines.Embroidery.Formats;

/// <summary>VP4 wraps chunked metadata and colour blocks in a nested container.</summary>
internal static class Vp4Format
{
    private const int HeaderSize = 29;
    private const uint TagThread = 0x64726874;
    private const uint TagHoop = 0x706f6f68;
    private const int MaxThreads = 1024;
    private const int MaxShort = 127;
    private const int MaxLong = 32767;
    private const int Escape = 0x80;
    private const int EscapeLong = 0x01;
    private const int EscapeTrim = 0x03;
    private const string HoopName = "UniLarge3";
    private const string HoopMachine = "Universal";

    private static readonly byte[] Header =
    [
        0x25, 0x56, 0x70, 0x34, 0x25, 0x01, 0x00, 0x00, 0x00, 0x4d, 0x73, 0x61, 0x0a,
        0xdf, 0x74, 0x29, 0x3c, 0x87, 0x6b, 0x44, 0x2c, 0x84, 0x2f, 0x00, 0x3c, 0x7c,
        0xf7, 0xe7, 0xa0,
    ];

    private static readonly byte[] NodeTable =
    [
        0x02, 0x00, 0x6e, 0x74, 0x65, 0x73, 0x00, 0x00, 0x73, 0x74, 0x67, 0x73, 0x00, 0x00,
    ];

    private sealed record Block((int X, int Y) Start, List<(bool Trim, int X, int Y)> Records);

    private sealed record DecodedBlock((int X, int Y) Start, float[] Points);

    public static EmbroideryPattern Read(byte[] data)
    {
        if (data.Length < HeaderSize || Encoding.Latin1.GetString(data, 0, 5) != "%Vp4%")
            throw new InvalidDataException("Invalid VP4 header.");
        var design = FindDesign(data) ?? throw new InvalidDataException("VP4 design data not found.");
        var metadata = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        if (FindHoop(data) is { } info)
        {
            metadata["hoop"] = info.Name;
            metadata["machine"] = info.Machine;
            metadata["hoopWidth"] = info.Width.ToString();
            metadata["hoopHeight"] = info.Height.ToString();
        }
        var stitches = new EmbroideryStitchBuffer(4096);
        double x = 0, y = 0;
        for (var i = 0; i < design.Blocks.Count; i++)
        {
            var block = design.Blocks[i];
            if (RoundInt(x) != block.Start.X || RoundInt(y) != block.Start.Y)
            {
                stitches.Push(block.Start.X, block.Start.Y, EmbroideryCommand.Jump);
                x = block.Start.X;
                y = block.Start.Y;
            }
            for (var j = 0; j < block.Points.Length; j += StitchStride)
            {
                x = block.Points[j];
                y = block.Points[j + 1];
                stitches.Push(x, y, (EmbroideryCommand)block.Points[j + 2]);
            }
            if (i + 1 < design.Blocks.Count)
                stitches.Push(x, y, EmbroideryCommand.ColorChange);
        }
        stitches.Push(x, y, EmbroideryCommand.End);
        return new EmbroideryPattern(stitches.ToArray(), stitches.Count, design.Threads, metadata);
    }

    // Header, info, hoop and sbds/sbdn nodes mirror the shipped VP4 layout.
    public static byte[] Write(EmbroideryPattern pattern, string? variant = null)
    {
        var blocks = SplitBlocks(pattern);
        var design = WriteDesignSection(blocks, pattern.Threads);
        var stitchTotal = blocks.Sum(b => 1 + b.Records.Count);
        var info = new EmbroideryByteWriter(64);
        info.WriteString("nttn");
        info.WriteU32LE(0);
        info.WriteU32LE(NodeTable.Length);
        info.WriteBytes(NodeTable);
        info.WriteU32LE(stitchTotal);
        info.WriteU32LE(blocks.Count);
        info.WriteU16LE(1);
        info.WriteU16LE(RoundInt(pattern.Bounds.MinX) & 0xffff);
        info.WriteU16LE(RoundInt(pattern.Bounds.MinY) & 0xffff);
        info.WriteU16LE(RoundInt(pattern.Bounds.MaxX) & 0xffff);
        info.WriteU16LE(RoundInt(pattern.Bounds.MaxY) & 0xffff);
        var infoBody = info.ToArray();

        var hoopName = Ascii(Metadata(pattern, "hoop") ?? HoopName, 64);
        var hoopMachine = Ascii(Metadata(pattern, "machine") ?? HoopMachine, 64);
        var hoop = new EmbroideryByteWriter(128);
        hoop.WriteU16LE(hoopName.Length);
        hoop.WriteBytes(hoopName);
        hoop.WriteU16LE(hoopMachine.Length);
        hoop.WriteBytes(hoopMachine);
        hoop.WriteU8(1);
        var designWidth = RoundInt(pattern.Bounds.MaxX - pattern.Bounds.MinX);
        var designHeight = RoundInt(pattern.Bounds.MaxY - pattern.Bounds.MinY);
        var sourceWidth = double.TryParse(Metadata(pattern, "hoopWidth"), out var w) ? w : double.NaN;
        var sourceHeight = double.TryParse(Metadata(pattern, "hoopHeight"), out var h) ? h : double.NaN;
        hoop.WriteU16LE(double.IsFinite(sourceWidth) && sourceWidth > 0 ? (int)sourceWidth : Math.Max(2600, designWidth + 200));
        hoop.WriteU16LE(double.IsFinite(sourceHeight) && sourceHeight > 0 ? (int)sourceHeight : Math.Max(2000, designHeight + 200));
        var hoopBody = hoop.ToArray();

        var sbdn = new EmbroideryByteWriter(design.Length + 64);
        sbdn.WritePadding(17);
        sbdn.WriteString("nttn");
        sbdn.WriteU32LE(0);
        sbdn.WriteU32LE(NodeTable.Length);
        sbdn.WriteBytes(NodeTable);
        sbdn.WriteU8(0);
        sbdn.WriteBytes(design);
        var sbdnBody = sbdn.ToArray();

        // sbds wraps the sbdn body, which holds the node table and design section.
        var sbds = new EmbroideryByteWriter(sbdnBody.Length + 16);
        sbds.WriteU16LE(1);
        sbds.WriteString("sbdn");
        sbds.WriteU32LE(0);
        sbds.WriteU32LE(sbdnBody.Length);
        sbds.WriteBytes(sbdnBody);
        var sbdsBody = sbds.ToArray();

        var output = new EmbroideryByteWriter(2048 + sbdsBody.Length);
        output.WriteBytes(Header);
        output.WriteString("info");
        output.WriteU32LE(0);
        output.WriteU32LE(infoBody.Length);
        output.WriteBytes(infoBody);
        output.WriteU8(0x01);
        output.WriteString("hoop");
        output.WriteU32LE(0);
        output.WriteU32LE(hoopBody.Length);
        output.WriteBytes(hoopBody);
        output.WriteU8(0x00);
        output.WriteString("sbds");
        output.WriteU32LE(0);
        output.WriteU32LE(sbdsBody.Length);
        output.WriteBytes(sbdsBody);
        return output.ToArray();
    }

    private static string? Metadata(EmbroideryPattern pattern, string key) =>
        pattern.Metadata.TryGetValue(key, out var value) ? value : null;

    private static byte[] Ascii(string value, int maxLength) =>
        Encoding.Latin1.GetBytes(value.Length > maxLength ? value[..maxLength] : value);

    private static bool IsChunkName(byte[] data, int offset)
    {
        if (offset + 4 > data.Length)
            return false;
        for (var i = 0; i < 4; i++)
        {
            var c = data[offset + i];
            if (c < 0x30 || c > 0x7a || (c > 0x39 && c < 0x61))
                return false;
        }
        return true;
    }

    // VP4 strings store a U16BE length before Latin1 characters.
    private static bool TryReadString(byte[] data, int offset, int end, out string value, out int next)
    {
        value = "";
        next = offset;
        if (offset + 2 > end)
            return false;
        var length = ReadU16LE(data, offset);
        var start = offset + 2;
        if (start + length > end || length > 4096)
            return false;
        value = Encoding.Latin1.GetString(data, start, length);
        next = start + length;
        return true;
    }

    private static (string Name, string Machine, int Width, int Height)? FindHoop(byte[] data)
    {
        var pos = HeaderSize;
        for (var guard = 0; guard < 4096 && pos + 12 <= data.Length; guard++)
        {
            if (!IsChunkName(data, pos))
            {
                pos++;
                continue;
            }
            var size = ReadU32LE(data, pos + 8);
            if (size > (uint)(data.Length - pos - 12))
                return null;
            if (ReadU32LE(data, pos) == TagHoop)
            {
                var end = pos + 12 + (int)size;
                if (!TryReadString(data, pos + 12, end, out var name, out var next))
                    return null;
                if (!TryReadString(data, next, end, out var machine, out var afterMachine))
                    return null;
                if (afterMachine + 5 > end)
                    return null;
                return (name, machine, ReadU16LE(data, afterMachine + 1), ReadU16LE(data, afterMachine + 3));
            }
            pos += 12 + (int)size;
        }
        return null;
    }

    // Design section starts with block count and origin, then thrd nodes and bodies.
    private static (List<DecodedBlock> Blocks, List<EmbroideryThread> Threads)? ParseDesignSection(byte[] data, int basePos)
    {
        if (basePos + 8 > data.Length)
            return null;
        var blockCount = ReadU32LE(data, basePos);
        if (blockCount < 1 || blockCount > MaxThreads)
            return null;
        int x = ReadS16LE(data, basePos + 4);
        int y = ReadS16LE(data, basePos + 6);
        var pos = basePos + 8;
        var blocks = new List<DecodedBlock>();
        var threads = new List<EmbroideryThread>();
        for (var i = 0; i < (int)blockCount; i++)
        {
            if (pos + 12 > data.Length || ReadU32LE(data, pos) != TagThread)
                return null;
            var size = ReadU32LE(data, pos + 8);
            if (size > (uint)(data.Length - pos - 12))
                return null;
            var payloadEnd = pos + 12 + (int)size;
            if (!TryReadString(data, pos + 12, payloadEnd, out var brand, out var afterBrand))
                return null;
            if (!TryReadString(data, afterBrand, payloadEnd, out var catalog, out var afterCatalog))
                return null;
            if (!TryReadString(data, afterCatalog, payloadEnd, out var name, out var afterName))
                return null;
            if (afterName + 7 > payloadEnd)
                return null;
            var rgbPos = afterName + 2;
            threads.Add(new EmbroideryThread(
                RgbToHex(data[rgbPos], data[rgbPos + 1], data[rgbPos + 2]),
                name.Length > 0 ? name : null,
                catalog.Length > 0 ? catalog : null,
                brand.Length > 0 ? brand : null));
            pos = payloadEnd;
            if (pos + 4 > data.Length)
                return null;
            var bodyLength = ReadU32LE(data, pos);
            pos += 4;
            if (bodyLength % 2 != 0 || bodyLength > (uint)(data.Length - pos))
                return null;
            var decoded = DecodeBlock(data, pos, pos + (int)bodyLength, x, y);
            if (decoded is null)
                return null;
            blocks.Add(new DecodedBlock((x, y), decoded));
            pos += (int)bodyLength;
            if (i + 1 < (int)blockCount)
            {
                if (pos + 4 > data.Length)
                    return null;
                x = ReadS16LE(data, pos);
                y = ReadS16LE(data, pos + 2);
                pos += 4;
            }
        }
        return (blocks, threads);
    }

    // Escapes 0x80 0x01 carry long moves, 0x80 0x03 trims and 0x80 0x02 is skipped.
    private static float[]? DecodeBlock(byte[] data, int start, int end, int x, int y)
    {
        var buffer = new EmbroideryStitchBuffer(256);
        var pos = start;
        int cx = x, cy = y;
        while (pos + 1 < end)
        {
            var first = data[pos];
            var second = data[pos + 1];
            pos += 2;
            if (first != Escape)
            {
                cx += (sbyte)first;
                cy += (sbyte)second;
                buffer.Push(cx, cy, EmbroideryCommand.Stitch);
                continue;
            }
            if (second == EscapeTrim)
            {
                buffer.Push(cx, cy, EmbroideryCommand.Trim);
                continue;
            }
            if (second == 0x02)
                continue;
            if (second != EscapeLong || pos + 4 > end)
                return null;
            cx += ReadS16LE(data, pos);
            cy += ReadS16LE(data, pos + 2);
            pos += 4;
            buffer.Push(cx, cy, EmbroideryCommand.Stitch);
        }
        return pos == end ? buffer.ToArray() : null;
    }

    private static (List<DecodedBlock> Blocks, List<EmbroideryThread> Threads)? FindDesign(byte[] data)
    {
        (List<DecodedBlock> Blocks, List<EmbroideryThread> Threads)? best = null;
        var last = data.Length - 8;
        for (var pos = HeaderSize + 8; pos < last; pos++)
        {
            if (pos + 4 > data.Length || ReadU32LE(data, pos) != TagThread)
                continue;
            var parsed = ParseDesignSection(data, pos - 8);
            if (parsed is not null)
                best = parsed;
        }
        return best;
    }

    // Signed byte deltas stay in range; long moves use 0x80 0x01 escapes.
    private static void WriteDelta(EmbroideryByteWriter buf, int dx, int dy)
    {
        while (Math.Abs(dx) > MaxLong || Math.Abs(dy) > MaxLong)
        {
            var sx = Math.Clamp(dx, -MaxLong, MaxLong);
            var sy = Math.Clamp(dy, -MaxLong, MaxLong);
            buf.WriteBytes([Escape, EscapeLong]);
            buf.WriteU16LE(sx & 0xffff);
            buf.WriteU16LE(sy & 0xffff);
            dx -= sx;
            dy -= sy;
        }
        if (dx is < -MaxShort or > MaxShort || dy is < -MaxShort or > MaxShort)
        {
            buf.WriteBytes([Escape, EscapeLong]);
            buf.WriteU16LE(dx & 0xffff);
            buf.WriteU16LE(dy & 0xffff);
            return;
        }
        buf.WriteS8(dx);
        buf.WriteS8(dy);
    }

    private static List<Block> SplitBlocks(EmbroideryPattern pattern)
    {
        var blocks = new List<Block>();
        Block? current = null;
        int x = 0, y = 0;
        for (var i = 0; i < pattern.StitchCount; i++)
        {
            var baseIdx = i * StitchStride;
            var command = (EmbroideryCommand)pattern.Stitches[baseIdx + 2];
            if (command == EmbroideryCommand.End)
                break;
            if (command is EmbroideryCommand.ColorChange or EmbroideryCommand.Stop)
            {
                current = null;
                continue;
            }
            var px = RoundInt(pattern.Stitches[baseIdx]);
            var py = RoundInt(pattern.Stitches[baseIdx + 1]);
            if (command == EmbroideryCommand.Trim)
            {

                // A trim without an active block opens one at the current needle.
                if (current is null)
                {
                    current = new Block((x, y), []);
                    blocks.Add(current);
                }
                current.Records.Add((true, x, y));
                continue;
            }
            if (current is null)
            {
                var records = command is EmbroideryCommand.Stitch or EmbroideryCommand.SequinEject
                    ? new List<(bool, int, int)> { (false, px, py) }
                    : [];
                current = new Block((px, py), records);
                blocks.Add(current);
            }
            else if (command == EmbroideryCommand.Jump && current.Records.Count == 0)
            {
                current = current with { Start = (px, py) };
                blocks[^1] = current;
            }
            else
            {
                current.Records.Add((false, px, py));
            }
            x = px;
            y = py;
        }
        if (blocks.Count == 0)
            blocks.Add(new Block((0, 0), []));
        return blocks;
    }

    // Thrd nodes store brand, catalog, name and a 24-bit RGB colour.
    private static void WriteThreadNode(EmbroideryByteWriter output, EmbroideryThread thread)
    {
        var brand = Ascii(thread.Brand ?? "", 64);
        var catalog = Ascii(thread.Catalog ?? "", 32);
        var name = Ascii(thread.Name ?? thread.Color, 64);
        var payload = new EmbroideryByteWriter(128);
        foreach (var bytes in new[] { brand, catalog, name })
        {
            payload.WriteU16LE(bytes.Length);
            payload.WriteBytes(bytes);
        }
        payload.WriteBytes([0x08, 0x28]);
        var (r, g, b) = EmbroideryWriterHelpers.ThreadToRgb(thread);
        payload.WriteBytes([(byte)r, (byte)g, (byte)b]);
        payload.WriteU16LE(0);
        var body = payload.ToArray();
        output.WriteString("thrd");
        output.WriteU32LE(0);
        output.WriteU32LE(body.Length);
        output.WriteBytes(body);
    }

    private static byte[] WriteDesignSection(List<Block> blocks, List<EmbroideryThread> threads)
    {
        var output = new EmbroideryByteWriter(blocks.Count * 512);
        output.WriteU32LE(blocks.Count);
        output.WriteU16LE(blocks[0].Start.X & 0xffff);
        output.WriteU16LE(blocks[0].Start.Y & 0xffff);
        for (var i = 0; i < blocks.Count; i++)
        {
            var block = blocks[i];
            WriteThreadNode(output, i < threads.Count ? threads[i] : new EmbroideryThread("#000000"));
            var body = new EmbroideryByteWriter(block.Records.Count * 6 + 8);
            int x = block.Start.X, y = block.Start.Y;

            // Trims emit 0x80 0x03; moves encode signed deltas from the block start.
            foreach (var move in block.Records)
            {
                if (move.Trim)
                {
                    body.WriteBytes([Escape, EscapeTrim]);
                    continue;
                }
                WriteDelta(body, move.X - x, move.Y - y);
                x = move.X;
                y = move.Y;
            }
            var bytes = body.ToArray();
            output.WriteU32LE(bytes.Length);
            output.WriteBytes(bytes);

            // Block starts bridge consecutive colour sections.
            if (i + 1 < blocks.Count)
            {
                output.WriteU16LE(blocks[i + 1].Start.X & 0xffff);
                output.WriteU16LE(blocks[i + 1].Start.Y & 0xffff);
            }
        }
        return output.ToArray();
    }
}
