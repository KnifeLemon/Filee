// Packs files the way Windows keeps them compressed in place (see WofStream), independently of the decoders: pieces and
// their table, XPRESS and LZX with fixed code lengths, both with greedy matches.

using System.Buffers.Binary;

namespace Filee.Engines.Tests;

internal static class WofBuilder
{
    /// <summary>The reparse point's data behind its tag and size: the file provider and the method.</summary>
    public static byte[] Reparse(int method, uint provider = 2)
    {
        var data = new byte[24];
        BinaryPrimitives.WriteUInt32LittleEndian(data, 0x80000017);
        data[4] = 16;
        data[8] = 1;
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(12), provider);
        data[16] = 1;
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(20), method);
        return data;
    }

    /// <summary>The stream "WofCompressedData" of <paramref name="data"/>; <paramref name="xpress"/> may replace the test's own XPRESS encoder.</summary>
    public static byte[] Pack(byte[] data, int method, Func<byte[], byte[]?>? xpress = null)
    {
        var pieces = new List<byte[]>();
        foreach (var piece in data.Chunk(method switch { 0 => 4096, 1 => 32768, 2 => 8192, _ => 16384 }))
        {
            var packed = method == 1 ? Lzx(piece) : xpress is null ? Xpress(piece) : xpress(piece);
            pieces.Add(packed is null || packed.Length >= piece.Length ? piece : packed);
        }
        var output = new MemoryStream();
        var place = 0;
        foreach (var piece in pieces.SkipLast(1))
            output.Write(BitConverter.GetBytes(place += piece.Length));
        foreach (var piece in pieces)
            output.Write(piece);
        return output.ToArray();
    }

    /// <summary>A Windows image (.wim) without images that holds <paramref name="data"/> as one resource, packed the same way.</summary>
    public static byte[] Wim(byte[] data, int method, Func<byte[], byte[]?>? xpress = null)
    {
        var packed = Pack(data, method, xpress);
        var output = new MemoryStream();
        var w = new BinaryWriter(output);
        void Resource(long size, byte flags, long offset, long original)
        {
            w.Write((ulong)size | (ulong)flags << 56);
            w.Write(offset);
            w.Write(original);
        }
        const int header = 208, entry = 50;
        w.Write("MSWIM\0\0\0"u8);
        w.Write(header);
        w.Write(0x00010D00);
        w.Write(0x2 | (method == 1 ? 0x40000 : 0x20000)); // compressed; LZX or XPRESS
        w.Write(method switch { 0 => 4096, 1 => 32768, 2 => 8192, _ => 16384 });
        w.Write(new byte[16]); // GUID
        w.Write((ushort)1);
        w.Write((ushort)1);
        w.Write(0); // images
        var xml = System.Text.Encoding.Unicode.GetBytes("\uFEFF<WIM></WIM>");
        Resource(entry, 0, header + packed.Length, entry); // the table of resources
        Resource(xml.Length, 0, header + packed.Length + entry, xml.Length);
        w.Write(new byte[header - (int)output.Position]);
        w.Write(packed);
        Resource(packed.Length, 4, header, data.Length);
        w.Write((ushort)1);
        w.Write(1);
        w.Write(System.Security.Cryptography.SHA1.HashData(data));
        w.Write(xml);
        return output.ToArray();
    }

    private static List<(int Length, int Value)> Matches(byte[] data, int maxLength)
    {
        var items = new List<(int, int)>();
        var last = new Dictionary<int, int>();
        for (var at = 0; at < data.Length;)
        {
            var key = at + 3 <= data.Length ? data[at] | data[at + 1] << 8 | data[at + 2] << 16 : -1;
            var length = 0;
            var from = key >= 0 && last.TryGetValue(key, out var seen) ? seen : -1;
            while (from >= 0 && at + length < data.Length && length < maxLength && data[from + length] == data[at + length])
                length++;
            if (key >= 0)
                last[key] = at;
            items.Add(length >= 3 ? (length, at - from) : (0, data[at]));
            at += Math.Max(1, length >= 3 ? length : 1);
        }
        return items;
    }

    // ───────── XPRESS, every symbol 9 bits long ─────────

    public static byte[] Xpress(byte[] data)
    {
        // Laid out as the decoder reads it: two words, then a word whenever fewer than 16 spare bits are left; the
        // bytes of a long length go where the next word would.
        var output = new List<byte>(Enumerable.Repeat((byte)0x99, 256)) { 0, 0, 0, 0 };
        var words = new List<int> { 256, 258 };
        var bits = new List<bool>();
        var extra = 16;
        void Put(int value, int count)
        {
            for (var i = count - 1; i >= 0; i--)
                bits.Add((value >> i & 1) != 0);
            extra -= count;
            if (extra >= 0)
                return;
            extra += 16;
            words.Add(output.Count);
            output.AddRange([0, 0]);
        }
        foreach (var (length, value) in Matches(data, 65535))
        {
            if (length == 0)
            {
                Put(value, 9);
                continue;
            }
            var distanceBits = System.Numerics.BitOperations.Log2((uint)value);
            var rest = length - 3;
            Put(256 + distanceBits * 16 + Math.Min(rest, 15), 9);
            if (rest >= 15 + 255)
                output.AddRange([255, (byte)rest, (byte)(rest >> 8)]);
            else if (rest >= 15)
                output.Add((byte)(rest - 15));
            Put(value - (1 << distanceBits), distanceBits);
        }
        for (var i = 0; i < bits.Count; i++)
        {
            if (bits[i])
                output[words[i / 16] + (i % 16 < 8 ? 1 : 0)] |= (byte)(0x80 >> i % 8);
        }
        return [.. output];
    }

    // ───────── LZX as in Windows images: one verbatim block ─────────

    public static byte[] Lzx(byte[] piece)
    {
        var data = (byte[])piece.Clone();
        // Calls (E8) hold the place they lead to instead of the distance, as in a file of 12,000,000 bytes.
        const int fileSize = 12_000_000;
        for (var i = 0; i < data.Length - 10; i++)
        {
            if (data[i] != 0xE8)
                continue;
            var distance = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(i + 1));
            if (distance >= -i && distance < fileSize)
                BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(i + 1), distance < fileSize - i ? distance + i : distance - fileSize);
            i += 4;
        }

        var bits = new List<bool>();
        void Put(int value, int count)
        {
            for (var i = count - 1; i >= 0; i--)
                bits.Add((value >> i & 1) != 0);
        }
        // A tree's lengths as differences from none before, by a tree of two codes: "low" is 0, the next symbol 1.
        void Lengths(int low, IEnumerable<bool> next)
        {
            for (var i = 0; i < 20; i++)
                Put(i == low || i == low + 1 ? 1 : 0, 4);
            foreach (var one in next)
                Put(one ? 1 : 0, 1);
        }
        Put(1, 3);
        if (data.Length == 32768)
            Put(1, 1);
        else
            Put(data.Length, 17);
        // Main tree: 16 codes of 8 bits (symbols 0 to 15), 480 of 9. Length tree: 7 of 7 bits, 242 of 8.
        Lengths(8, Enumerable.Range(0, 256).Select(i => i < 16));
        Lengths(8, Enumerable.Repeat(false, 240));
        Lengths(9, Enumerable.Range(0, 249).Select(i => i < 7));
        void Main(int symbol) => Put(symbol < 16 ? symbol : symbol + 16, symbol < 16 ? 8 : 9);
        foreach (var (length, value) in Matches(data, 257))
        {
            if (length == 0)
            {
                Main(value);
                continue;
            }
            var offset = value + 2;
            var (slot, start, extra) = (3, 3, 0);
            while (offset >= start + (1 << extra))
            {
                start += 1 << extra;
                slot++;
                extra = slot < 4 ? 0 : slot / 2 - 1;
            }
            Main(256 + slot * 8 + Math.Min(length - 2, 7));
            if (length - 2 >= 7)
                Put(length - 9 < 7 ? length - 9 : length - 9 + 7, length - 9 < 7 ? 7 : 8);
            Put(offset - start, extra);
        }
        while (bits.Count % 16 != 0)
            bits.Add(false);
        var output = new byte[bits.Count / 8];
        for (var i = 0; i < bits.Count; i++)
        {
            if (bits[i])
                output[i / 16 * 2 + (i % 16 < 8 ? 1 : 0)] |= (byte)(0x80 >> i % 8);
        }
        return output;
    }
}
